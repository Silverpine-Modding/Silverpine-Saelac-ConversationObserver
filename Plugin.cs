using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using Silverpine.ModdingTools;
using UnityEngine;

namespace ConversationObserver;

[BepInPlugin(PluginGuid, PluginName, PluginVersion)]
[BepInDependency(Silverpine.ModdingTools.Plugin.PluginGuid, "1.9.3")]
public sealed class Plugin : BaseUnityPlugin
{
    public const string PluginGuid = "salt.silverpine.conversationobserver";
    public const string PluginName = "Conversation Observer";
    public const string PluginVersion = "1.0.6";

    private void Awake()
    {
        // The main-menu host is destroyed on New Game. Only roll back a failed startup.
        var harmony = new Harmony(PluginGuid);
        try
        {
            harmony.PatchAll(typeof(Plugin).Assembly);
            ConversationObserverController.Register();
        }
        catch
        {
            DialogueActions.UnregisterOwner(PluginGuid);
            DialoguePromptTransforms.UnregisterOwner(PluginGuid);
            harmony.UnpatchSelf();
            throw;
        }
    }
}

internal static partial class ConversationObserverController
{
    private static DialogBox box;
    private static List<NeuralNPC> group;
    private static NeuralNPC queued;
    private static string playerDraft;
    internal static bool IsPlayerAway { get; private set; }

    private static bool Observing => IsPlayerAway && box != null && box.isOpen
        && box == DialogBox.Instance && ReferenceEquals(group, NeuralNPC.multiDialogParticipants)
        && !SerializationManager.loadingSave;

    internal static void Register()
    {
        DialoguePromptTransforms.Register(Plugin.PluginGuid, new DialoguePromptTransformDefinition
        {
            Id = Plugin.PluginGuid + ".away-prompt",
            Order = -1000,
            IsActive = context => Observing && Member(context.Npc),
            TransformText = (context, section, text) => section == DialoguePromptTextSection.Environment
                ? AwayPrompt.Transform(text, PlayerName, context.Npc.GetFinalName()) : text
        });
        DialogueActions.Register(Plugin.PluginGuid, new DialogueActionDefinition
        {
            Id = Plugin.PluginGuid + ".step-away",
            Label = "Step Away",
            Order = -200,
            RequireNpc = true,
            AllowInContinueOnlyMode = true,
            IsVisible = context => CanStepAway(context.DialogBox, context.Npc),
            // The menu closes asynchronously. Its original speaker may be gone.
            OnSelected = context =>
            {
                if (context.DialogBox == DialogBox.Instance && context.Npc == NeuralNPC.currentActiveDialogNeuralNPC)
                    StepAway();
            }
        });
    }

    private static string PlayerName => Player.Instance != null &&
        !string.IsNullOrWhiteSpace(Player.Instance.playerName) ? Player.Instance.playerName : "The player";

    private static bool Member(NeuralNPC npc) => npc != null && group.Contains(npc);

    private static bool HasPair(List<NeuralNPC> participants)
    {
        if (participants == null || participants.Count < 2) return false;
        NeuralNPC first = null;
        foreach (var npc in participants)
        {
            if (npc == null) continue;
            if (first == null) first = npc;
            else if (npc != first) return true;
        }
        return false;
    }

    private static bool CanStepAway(DialogBox dialog, NeuralNPC npc) =>
        !IsPlayerAway && dialog != null && dialog == DialogBox.Instance && dialog.isOpen
        && !dialog.endDialogQueued && !SerializationManager.loadingSave
        && npc != null && npc == NeuralNPC.currentActiveDialogNeuralNPC
        && groupInput && HasPair(NeuralNPC.multiDialogParticipants)
        && NeuralNPC.multiDialogParticipants.Contains(npc);

    private static void StepAway()
    {
        var dialog = DialogBox.Instance;
        var active = NeuralNPC.currentActiveDialogNeuralNPC;
        if (!CanStepAway(dialog, active) || !Ready(dialog)) return;
        var participants = NeuralNPC.multiDialogParticipants;
        var names = new List<string>(participants.Count);
        for (int i = 0; i < participants.Count; i++)
        {
            var npc = participants[i];
            if (npc == null || npc.dialogElements == null)
            {
                Notify("The conversation is changing. Try again when all NPCs are ready.");
                return;
            }
            if (participants.IndexOf(npc) == i) names.Add(npc.GetFinalName());
        }

        box = dialog;
        group = participants;
        var next = ChooseNextNpc(active);
        string name = PlayerName;
        string present = NeuralNPC.ToAnd(names);
        var input = Input(box);
        playerDraft = DialogueInputActors.CurrentNpc == null ? input.text : "";
        input.text = "";
        IsPlayerAway = true;
        AddSystemTurn(name + " stepped away and is no longer present in this conversation. "
            + "The only present speakers are " + present + ". Do not address, consult, wait for, "
            + "or select " + name + " as a speaker until a system message says that " + name + " returned.");
        Notify(name + " stepped away. Use Interrupt to rejoin the conversation.");
        Generate(next, null, null);
    }

    // Use first occurrences so a repeated entry cannot starve later participants.
    private static NeuralNPC ChooseNextNpc(NeuralNPC speaker)
    {
        if (!HasPair(group)) return null;
        if (!Member(speaker)) speaker = NeuralNPC.currentActiveDialogNeuralNPC;
        int start = speaker == null ? -1 : group.IndexOf(speaker);
        for (int i = 1; i <= group.Count; i++)
        {
            int index = (start + i) % group.Count;
            var npc = group[index];
            if (npc != null && npc != speaker && group.IndexOf(npc) == index) return npc;
        }
        return null;
    }

    internal static bool SelectSpeaker(NeuralNPC speaker, NeuralNPC toAsk, ref Task<NeuralNPC> result)
    {
        if (!Observing || (!Member(speaker) && !Member(toAsk) &&
            speaker != NeuralNPC.currentActiveDialogNeuralNPC)) return true;
        var next = ChooseNextNpc(speaker);
        if (next == null) Rejoin();
        result = Task.FromResult(next);
        return false;
    }

    internal static void BeforeGeneration(NeuralNPC speaker)
    {
        if (!Observing || !Member(speaker)) return;
        // Keep the actual NPC line last for translation, expression and action queries.
        // Only a committed continuation needs a boundary for CheckMemoryCompression.
        AddSystemTurn(null, speaker);
    }

    private static void AddSystemTurn(string message, NeuralNPC continuing = null)
    {
        for (int index = 0; index < group.Count; index++)
        {
            var npc = group[index];
            if (npc == null || npc.dialogElements == null) continue;
            var history = npc.dialogElements;
            if (continuing != null)
            {
                int i = history.Count - 1;
                while (i >= 0 && history[i].speakerType == SpeakerType.NewDialogMarker) i--;
                if (i >= 0 && history[i].speakerType == SpeakerType.System) continue;
                message ??= "Only the NPCs still present may speak. Next speaker: "
                    + continuing.GetFinalName() + ".";
            }
            else if (AlreadyRecorded(index, history)) continue;
            history.AddToDialog(SpeakerType.System, message);
        }
    }

    private static bool AlreadyRecorded(int index, List<NeuralNPC.DialogElement> history)
    {
        for (int i = 0; i < index; i++)
            if (group[i] != null && ReferenceEquals(history, group[i].dialogElements)) return true;
        return false;
    }

    private static void Rejoin()
    {
        if (!Observing) return;
        if (!Member(NeuralNPC.currentActiveDialogNeuralNPC))
        {
            var remaining = FirstRemaining();
            if (remaining == null) { Reset(); return; }
            NeuralNPC.currentActiveDialogNeuralNPC = remaining;
        }
        var dialog = box;
        string draft = playerDraft;
        string name = PlayerName;
        AddSystemTurn(name + " returned and is once again present in the conversation. "
            + name + " may now be addressed and selected as the next speaker.");
        Reset();
        Input(dialog).text = draft;
        RefreshPortrait(dialog, restore: true);
        Notify(name + " rejoined the conversation.");
    }

    private static NeuralNPC FirstRemaining()
    {
        foreach (var npc in group)
            if (npc != null) return npc;
        return null;
    }

    internal static void Reset()
    {
        if (!IsPlayerAway) return;
        IsPlayerAway = false;
        group = null;
        box = null;
        queued = null;
        playerDraft = null;
        ClearInputState();
        DialogueInputActors.ClearAll();
    }

    private static void Notify(string message)
    {
        if (UpperNotificationUI.Instance != null) UpperNotificationUI.Instance.OneOff(message);
    }
}

[HarmonyPatch]
internal static class DialoguePatches
{
    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "GetNextMultiSpeaker")]
    private static bool Select(NeuralNPC speaker, NeuralNPC toAsk, ref Task<NeuralNPC> __result,
        bool __runOriginal) => __runOriginal &&
        ConversationObserverController.SelectSpeaker(speaker, toAsk, ref __result);

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "GenerateMultiDialog")]
    private static void Generating(NeuralNPC speaker, bool __runOriginal)
    {
        if (__runOriginal) ConversationObserverController.BeforeGeneration(speaker);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "DisplayMultiDialogText")]
    private static void DisplayGroup(NeuralNPC nextSpeaker, bool __runOriginal)
    {
        if (__runOriginal) ConversationObserverController.SetQueuedSpeaker(nextSpeaker);
    }

    [HarmonyPrefix, HarmonyPriority(Priority.Last)]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.DisplayText))]
    private static void Display(Action<string> inputCallback, bool __runOriginal)
    {
        if (__runOriginal) ConversationObserverController.Display(inputCallback);
    }

    // Respect modal/hidden UI guards before handling a turn. Run ahead of
    // providers that implement their own fallback for normal player input.
    [HarmonyPrefix, HarmonyPriority(Priority.Low)]
    [HarmonyBefore("salt.silverpine.dialogueimpersonator")]
    [HarmonyPatch(typeof(DialogBox), nameof(DialogBox.SendInput))]
    private static bool Send(DialogBox __instance, bool __runOriginal) =>
        __runOriginal && ConversationObserverController.AllowInput(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(DialogBox), "Update")]
    private static void Update(DialogBox __instance, bool __runOriginal)
    {
        if (__runOriginal) ConversationObserverController.Tick(__instance);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StopContinueOnlyMode))]
    private static bool Stop(DialogBox __instance) => ConversationObserverController.AllowStop(__instance);

    [HarmonyPrefix, HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StartContinueOnlyMode))]
    private static bool Start(DialogBox __instance, bool __runOriginal) =>
        __runOriginal && ConversationObserverController.AllowStart(__instance);

    [HarmonyPostfix, HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StopContinueOnlyMode))]
    private static void Stopped(DialogBox __instance, bool __runOriginal)
    {
        if (__runOriginal) ConversationObserverController.Interrupted(__instance);
    }

    [HarmonyPostfix, HarmonyPatch(typeof(DialogBox), nameof(DialogBox.CloseBox))]
    private static void Closed(DialogBox __instance)
    {
        // EndDialog can refuse Leave, e.g. during a guard conversation.
        if (!__instance.isOpen) ConversationObserverController.Closed(__instance);
    }

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "TriggerDialog")]
    private static void StartSolo() => ConversationObserverController.NewConversation();

    [HarmonyPrefix, HarmonyPatch(typeof(NeuralNPC), "TriggerMultiDialog")]
    private static void StartGroup() => ConversationObserverController.NewConversation();

    [HarmonyPrefix, HarmonyPatch(typeof(SerializationManager), nameof(SerializationManager.Load), typeof(string))]
    private static void Load() => ConversationObserverController.NewConversation();
}
