using System;
using System.Collections;
using System.Collections.Generic;
using HarmonyLib;
using Silverpine.ModdingTools;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace ConversationObserver;

internal static partial class ConversationObserverController
{
    private static readonly AccessTools.FieldRef<DialogBox, TMP_InputField> Input =
        AccessTools.FieldRefAccess<DialogBox, TMP_InputField>("inputField");
    private static readonly AccessTools.FieldRef<DialogBox, Button> Talk =
        AccessTools.FieldRefAccess<DialogBox, Button>("talkButton");
    private static readonly AccessTools.FieldRef<DialogBox, CanvasGroup> Canvas =
        AccessTools.FieldRefAccess<DialogBox, CanvasGroup>("globalCanvasGroup");
    private static readonly AccessTools.FieldRef<DialogBox, LayoutGroup> Menu =
        AccessTools.FieldRefAccess<DialogBox, LayoutGroup>("buttonOptionsLayoutGroup");
    private static readonly AccessTools.FieldRef<DialogBox, Action> CloseWindows =
        AccessTools.FieldRefAccess<DialogBox, Action>("OnWindowsShouldClose");
    private static readonly AccessTools.FieldRef<DialogBox, List<UpperButtonOption>> Options =
        AccessTools.FieldRefAccess<DialogBox, List<UpperButtonOption>>("lastUpperButtonOptions");
    private static readonly Action<DialogBox, List<UpperButtonOption>> Draw =
        (Action<DialogBox, List<UpperButtonOption>>)AccessTools.Method(typeof(DialogBox), "DrawUpperButtons")
            .CreateDelegate(typeof(Action<DialogBox, List<UpperButtonOption>>));
    private static readonly Func<DialogBox, bool, IEnumerator> AnimateMenu =
        (Func<DialogBox, bool, IEnumerator>)AccessTools.Method(typeof(DialogBox), "PopOutAnimationCoroutine")
            .CreateDelegate(typeof(Func<DialogBox, bool, IEnumerator>));
    private static readonly Action<NeuralNPC, Action, Action> Generate =
        (Action<NeuralNPC, Action, Action>)AccessTools.Method(typeof(NeuralNPC), "GenerateMultiDialog")
            .CreateDelegate(typeof(Action<NeuralNPC, Action, Action>));

    private const string Speak = "Speak as ";
    private static bool groupInput;
    private static Button button;
    private static TextMeshProUGUI label;
    private static string actorLabel;
    private static NeuralNPC actor;
    private static UpperButtonOption interrupt;
    private static bool manualInterrupt;
    private static int displayId;
    private static float nextActorCheck;

    // Resolve private members once during startup. A bad binding must fail before registration.
    static ConversationObserverController() { }

    internal static void SetQueuedSpeaker(NeuralNPC next)
    {
        if (Observing) queued = next;
    }

    internal static void Display(Action<string> callback)
    {
        displayId++;
        nextActorCheck = 0;
        // Silverpine builds the group callback in a closure nested in NeuralNPC.
        // Leave custom forms, solo dialogue and error prompts under their owners' control.
        Type owner = callback?.Method.DeclaringType;
        bool native = owner?.DeclaringType == typeof(NeuralNPC) && NeuralNPC.multiDialogParticipants != null;
        if (Observing && groupInput && !native && actor != null) Input(box).text = "";
        groupInput = native;
    }

    internal static void Closed(DialogBox dialog)
    {
        if (dialog == box || dialog == DialogBox.Instance) NewConversation();
    }

    internal static void NewConversation()
    {
        displayId++;
        groupInput = false;
        pendingRefresh = null;
        Reset();
    }

    private static void ClearInputState()
    {
        button = null;
        label = null;
        actor = null;
        actorLabel = null;
        authored = null;
        interrupt = null;
        nextActorCheck = 0;
        portraitActor = null;
        counterpart = null;
        pendingRefresh = null;
    }

    private static bool Ready(DialogBox dialog)
    {
        var talk = Talk(dialog);
        return !dialog.isAnimatingText && talk != null && talk.gameObject.activeSelf
            && talk.interactable && Canvas(dialog).blocksRaycasts;
    }

    private static TextMeshProUGUI ButtonLabel()
    {
        var talk = Talk(box);
        if (label == null || button != talk)
        {
            button = talk;
            label = talk.GetComponentInChildren<TextMeshProUGUI>(true);
        }
        return label;
    }

    private static NeuralNPC CurrentActor()
    {
        var selected = DialogueInputActors.CurrentNpc;
        return Member(selected) ? selected : null;
    }

    internal static void Tick(DialogBox dialog)
    {
        if (!IsPlayerAway && ReferenceEquals(pendingRefresh, null)) return;
        if (IsPlayerAway && !Observing) { Reset(); return; }
        if (ReferenceEquals(pendingRefresh, dialog) && !dialog.playerSwitchAnimationPlaying && !dialog.npcSwitchAnimationPlaying)
        {
            pendingRefresh = null;
            if (dialog.isOpen && !dialog.endDialogQueued && groupInput)
                RefreshPortrait(dialog, restore: !IsPlayerAway);
        }
        if (!IsPlayerAway || dialog != box || box.endDialogQueued || !groupInput || !Ready(box)) return;
        if (!Member(NeuralNPC.currentActiveDialogNeuralNPC))
        {
            // A location change can remove the NPC who just finished speaking.
            // Keep the queued respondent for the next turn when possible.
            var remaining = ChooseNextNpc(queued) ?? FirstRemaining();
            if (remaining == null) { Reset(); return; }
            NeuralNPC.currentActiveDialogNeuralNPC = remaining;
            RefreshPortrait(dialog, restore: false);
        }
        if (!HasPair(group))
        {
            // Interrupt replaces the callback that captured the old next speaker.
            box.StopContinueOnlyMode();
            return;
        }

        var text = ButtonLabel();
        if (text == null) return;
        if (text.text == "Talk")
        {
            // An impersonation add-on can redisplay a typed turn with no queued
            // speaker (e.g. after a failed translation). Keep Interrupt available.
            box.StartContinueOnlyMode();
        }
        if (text.text != "Continue" && !text.text.StartsWith(Speak, StringComparison.Ordinal)) return;
        var input = Input(box);
        // Modding Tools versions before 1.15.1 sort providers on every lookup.
        // Picker portrait callbacks and submissions always consult the live actor.
        // Poll only as a fallback for providers that make no visible UI changes.
        if (Time.unscaledTime < nextActorCheck && ReferenceEquals(actor, portraitActor)
            && (ReferenceEquals(counterpart, null) || Member(counterpart))
            && (ReferenceEquals(actor, null)
                ? text.text == "Continue" && !input.gameObject.activeSelf && input.text.Length == 0
                : Member(actor) && text.text == actorLabel && input.gameObject.activeSelf)) return;
        var selected = CurrentActor();
        nextActorCheck = Time.unscaledTime + 0.1f;
        if (!ReferenceEquals(selected, actor))
        {
            if (actor != null && selected != null) input.text = "";
            actor = selected;
            actorLabel = actor != null ? Speak + actor.GetFinalName() : null;
        }
        if (!ReferenceEquals(selected, portraitActor) ||
            (!ReferenceEquals(counterpart, null) && !Member(counterpart)))
            RefreshPortrait(box, restore: false);

        string expected = actorLabel ?? "Continue";
        if (text.text != expected) text.text = expected;
        if (selected == null)
        {
            if (input.text.Length != 0) input.text = "";
            if (input.gameObject.activeSelf) input.gameObject.SetActive(false);
        }
        else if (!input.gameObject.activeSelf)
        {
            input.gameObject.SetActive(true);
            input.ActivateInputField();
        }
    }

    internal static bool AllowInput(DialogBox dialog)
    {
        if (!Observing || dialog != box || !groupInput) return true;
        if (box.endDialogQueued || !Ready(box) || !HasPair(group)) return false;
        var input = Input(box);
        var selected = CurrentActor();
        if (selected != null)
        {
            if (!input.gameObject.activeSelf || string.IsNullOrWhiteSpace(input.text)
                || (actor != null && actor != selected))
                return false;
            string draft = input.text;
            // Providers can finish synchronously, including drawing the next turn.
            var previous = authored;
            authored = selected;
            if (!DialogueInputActors.TrySubmit(draft))
            {
                if (Observing) authored = previous;
                Notify("The selected NPC input add-on could not submit that line.");
            }
            else if (Observing && input != null && input.text == draft && DialogueInputActors.CurrentNpc == null)
                input.text = "";
            return false;
        }

        // Never pass an expired NPC draft or an empty Continue through player
        // translation, payments, status effects or playerInputAnything.
        if (ButtonLabel()?.text != "Continue" || input.text.Length != 0) return false;
        int id = displayId;
        var close = CloseWindows(box);
        if (close != null)
            foreach (Action handler in close.GetInvocationList())
            {
                try { handler(); }
                catch (Exception error) { Debug.LogException(error); }
            }
        if (id != displayId || !Observing) return false;
        if (Menu(box).GetComponent<CanvasGroup>().alpha == 1f)
            box.StartCoroutine(ContinueAfterMenu(box, id));
        else Continue(id);
        return false;
    }

    private static IEnumerator ContinueAfterMenu(DialogBox dialog, int id)
    {
        yield return dialog.StartCoroutine(AnimateMenu(dialog, true));
        Continue(id);
    }

    private static void Continue(int id)
    {
        if (id != displayId || !Observing || !groupInput || box.endDialogQueued
            || !Ready(box) || !HasPair(group) || CurrentActor() != null) return;
        var active = NeuralNPC.currentActiveDialogNeuralNPC;
        var next = Member(queued) && queued != active ? queued : ChooseNextNpc(active);
        if (next == null) return;
        authored = null;
        Generate(next, null, null);
    }

    internal static void TrackInterrupt(DialogBox dialog, UpperButtonOption option)
    {
        if (!Observing || dialog != box || option?.callback != dialog.StopContinueOnlyMode) return;
        interrupt = option;
        int id = displayId;
        option.callback = () =>
        {
            if (id != displayId || !Observing || dialog != box || box.endDialogQueued) return;
            manualInterrupt = true;
            try { dialog.StopContinueOnlyMode(); }
            finally { manualInterrupt = false; }
        };
    }

    internal static bool AllowStop(DialogBox dialog)
    {
        // Silverpine also calls StopContinueOnlyMode when an NPC action removes
        // the queued speaker. In that case keep the remaining pair talking.
        if (manualInterrupt || !Observing || dialog != box || !groupInput
            || ReferenceEquals(queued, null) || Member(queued)) return true;
        // Let the typewriter finish before restoring input, or its completion
        // callback will turn the newly restored Talk button back into Continue.
        if (!HasPair(group)) return !dialog.isAnimatingText;
        queued = ChooseNextNpc(NeuralNPC.currentActiveDialogNeuralNPC);
        return false;
    }

    internal static bool AllowStart(DialogBox dialog)
    {
        if (!Observing || dialog != box || !groupInput || dialog.endDialogQueued || HasPair(group)) return true;
        // The typewriter's completion callback can still hold a departed NPC.
        // Replace its input callback before exposing any controls to the user.
        dialog.StopContinueOnlyMode();
        return false;
    }

    internal static void Interrupted(DialogBox dialog)
    {
        if (!Observing || dialog != box || !groupInput || dialog.endDialogQueued) return;
        var options = Options(dialog);
        if (interrupt != null) options.Remove(interrupt);
        Rejoin();
        // The game destroys only the Interrupt row. Redraw from its own options
        // so Step Away is available immediately and other add-ons keep their rows.
        if (HasPair(NeuralNPC.multiDialogParticipants)) Draw(dialog, options);
    }
}

[HarmonyPatch(typeof(DialogBox), nameof(DialogBox.AddUpperButtonOption))]
internal static class InterruptButtonPatch
{
    private static void Prefix(DialogBox __instance, UpperButtonOption upperButtonOption) =>
        ConversationObserverController.TrackInterrupt(__instance, upperButtonOption);
}
