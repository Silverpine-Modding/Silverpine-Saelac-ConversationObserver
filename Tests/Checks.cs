using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx;
using HarmonyLib;
using KoboldSharp;
using Silverpine.ModdingTools;
using TMPro;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

namespace ConversationObserver.Checks;

[BepInPlugin("salt.silverpine.observer.checks", "Observer checks", "1.0.0")]
[BepInDependency("salt.silverpine.conversationobserver")]
[BepInDependency("salt.silverpine.dialogueimpersonator", BepInDependency.DependencyFlags.SoftDependency)]
public sealed class Checks : BaseUnityPlugin
{
    private static int count, requests, tokenChecks;
    private static NeuralNPC generated;
    private static bool denied, sawSpeech, sawBoundary;
    private static Action afterActions;
    private static string idleMeasurement;
    private static DialogBox Box => DialogBox.Instance;
    private static TMP_InputField InputField => Field<TMP_InputField>(Box, "inputField");
    private static Button Talk => Field<Button>(Box, "talkButton");
    private static Sprite Left => Field<Image>(Box, "playerImage").sprite;
    private static Sprite Right => Field<Image>(Box, "npcImage").sprite;
    private static Type Controller => AccessTools.TypeByName("ConversationObserver.ConversationObserverController");
    private static bool Away => (bool)AccessTools.Property(Controller, "IsPlayerAway").GetValue(null);
    private static T Field<T>(object obj, string name) => Traverse.Create(obj).Field(name).GetValue<T>();
    private static void Set(object obj, string name, object value) => Traverse.Create(obj).Field(name).SetValue(value);
    private static string FileName(string name) => Path.Combine(Paths.GameRootPath, name);

    private void Awake()
    {
        if (!Application.isBatchMode || !File.Exists(FileName("observer-test.instance"))) return;
        if (!string.Equals(Path.GetFullPath(Application.persistentDataPath), FileName("TestData"),
            StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Missing save isolation");

        var harmony = new Harmony("salt.silverpine.observer.checks");
        void Stub(Type type, string method, string replacement) => harmony.Patch(AccessTools.Method(type, method),
            prefix: new HarmonyMethod(typeof(Checks), replacement) { priority = Priority.Last });
        Stub(typeof(InferenceServerSetupHandler), "SetUp", nameof(Offline));
        Stub(typeof(InferenceServerSetupHandler), "GenerateSimpleLowTemp", nameof(Summary));
        Stub(typeof(NeuralNPC), "Generate", nameof(Reply));
        Stub(typeof(NeuralNPC), "GetDialogGenParams", nameof(Parameters));
        Stub(typeof(NeuralNPC), "UpdateRelationshipLevelTotalCap", nameof(Done));
        Stub(typeof(KoboldClient), "GetTokenCount", nameof(Tokens));
        Stub(typeof(NeuralNPC), "QueryExpression", nameof(Done));
        Stub(typeof(NeuralNPC), "GetActiveNPCFunctions", nameof(NoTools));
        // Inventory summaries normally put the box back into its loading UI.
        // These tests build an extra combined prompt while the buttons are live.
        Stub(typeof(WorldInventory), "HandleAsyncNPCVisibleObject", nameof(Done));
        Stub(typeof(NeuralNPC), "IsVendorActive", nameof(Offline));
        Stub(typeof(NeuralNPC), "QueryNPCFunctions", nameof(Actions));
        Stub(typeof(NeuralNPC), "GetNextMultiSpeaker", nameof(NoPlayer));
        Stub(typeof(DialogBox), "IsEndDialogAllowed", nameof(Exit));
        SceneManager.sceneLoaded += Begin;
    }

    private static bool Offline() => false;
    // Synthetic conversations do not set up world routines or tool targets.
    private static bool NoTools(ref List<NPCFunction> __result)
    {
        __result = new List<NPCFunction>();
        return false;
    }
    private static bool Done(ref Task __result) { __result = Task.CompletedTask; return false; }
    private static bool Tokens(ref Task<int> __result)
    {
        tokenChecks++;
        __result = Task.FromResult(4000);
        return false;
    }
    private static bool Parameters(ref Task<GenParams> __result)
    {
        __result = Task.FromResult<GenParams>(null);
        return false;
    }
    private static bool Summary(List<string> dialog, ref Task<string> __result)
    {
        __result = Task.FromResult(dialog.Last().Contains("knowledge base")
            ? "{\"entries\":[]}" : "heard a conversation.");
        return false;
    }
    private static bool Exit(ref bool __result)
    {
        // Fixture NPCs have no scheduled routine in some shuffled worlds.
        __result = !denied;
        return false;
    }
    private static bool NoPlayer(bool __runOriginal, ref Task<NeuralNPC> __result)
    {
        if (__runOriginal) __result = Task.FromResult<NeuralNPC>(null);
        return false;
    }
    private static bool Reply(NeuralNPC __instance, ref Task<string> __result)
    {
        generated = __instance;
        requests++;
        sawBoundary = generated.dialogElements.Last().speakerType == SpeakerType.System;
        __result = Task.FromResult("nods.* \"Hello there.\"");
        return false;
    }
    private static bool Actions(NeuralNPC __instance, ref Task __result)
    {
        sawSpeech = __instance.dialogElements.Last().speakerType == SpeakerType.NPC;
        afterActions?.Invoke();
        __result = Task.CompletedTask;
        return false;
    }

    private static void Begin(Scene scene, LoadSceneMode mode)
    {
        SceneManager.sceneLoaded -= Begin;
        new GameObject("Observer test runner").AddComponent<Runner>().StartCoroutine(Run());
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
        count++;
        File.AppendAllText(FileName("progress.txt"), message + "\n");
    }

    private static IEnumerator Run()
    {
        var steps = new Stack<IEnumerator>();
        steps.Push(Exercise());
        string result;
        while (true)
        {
            object item;
            try
            {
                if (steps.Count == 0)
                {
                    result = $"PASS {count} checks. {idleMeasurement}";
                    break;
                }
                var step = steps.Peek();
                if (!step.MoveNext()) { steps.Pop(); continue; }
                item = step.Current;
                if (item is IEnumerator inner) { steps.Push(inner); continue; }
            }
            catch (Exception ex) { result = ex.ToString(); break; }
            yield return item;
        }
        File.WriteAllText(FileName("result.txt"), result);
    }

    private static IEnumerator Ready()
    {
        float until = Time.realtimeSinceStartup + 12;
        int stable = 0;
        while (stable < 2)
        {
            yield return null;
            if (Time.realtimeSinceStartup > until) throw new TimeoutException("No ready dialogue input");
            if (Box.isAnimatingText || !Talk.gameObject.activeSelf || !Talk.interactable ||
                Box.npcSwitchAnimationPlaying || Box.playerSwitchAnimationPlaying ||
                !Field<CanvasGroup>(Box, "globalCanvasGroup").blocksRaycasts) stable = 0;
            else stable++;
        }
    }

    private static string Label(Button b) => b.GetComponentInChildren<TextMeshProUGUI>(true).text;
    private static Button Row(string name) => Field<LayoutGroup>(Box, "buttonOptionsLayoutGroup")
        .GetComponentsInChildren<Button>(true).LastOrDefault(b => b.gameObject.activeSelf && Label(b) == name);
    private static void Show(NeuralNPC speaker, NeuralNPC next = null)
    {
        NeuralNPC.currentActiveDialogNeuralNPC = speaker;
        Box.DisplayLoading("Opening", true);
        AccessTools.Method(typeof(NeuralNPC), "DisplayMultiDialogText").Invoke(null,
            new object[] { speaker, next, "Hi." });
    }
    private static void StepAway() => AccessTools.Method(Controller, "StepAway").Invoke(null, null);

    private static void MeasureIdle()
    {
        var tick = (Action<DialogBox>)AccessTools.Method(Controller, "Tick").CreateDelegate(typeof(Action<DialogBox>));
        var box = Box;
        var input = AccessTools.Field(typeof(DialogBox), "inputField");
        var button = AccessTools.Field(typeof(DialogBox), "talkButton");
        // Same ready Continue control and same provider registry for both paths.
        void Previous()
        {
            var field = (TMP_InputField)input.GetValue(box);
            var talk = (Button)button.GetValue(box);
            var label = talk.GetComponentInChildren<TextMeshProUGUI>();
            var group = NeuralNPC.multiDialogParticipants.Where(n => n != null).Distinct().ToList();
            if (group.Count < 2 || !talk.gameObject.activeSelf || label.text != "Continue") return;
            if (DialogueInputActors.CurrentNpc != null) return;
            label.text = "Continue";
            field.gameObject.SetActive(false);
        }
        double Measure(Action action)
        {
            for (int i = 0; i < 50; i++) action();
            var watch = new System.Diagnostics.Stopwatch();
            double[] elapsed = new double[5];
            for (int i = 0; i < elapsed.Length; i++)
            {
                watch.Restart();
                for (int j = 0; j < 1000; j++) action();
                watch.Stop();
                elapsed[i] = watch.Elapsed.TotalMilliseconds;
            }
            Array.Sort(elapsed);
            return elapsed[2];
        }
        double before = Measure(Previous);
        double after = Measure(() => tick(box));
        idleMeasurement = $"Median idle batch of 1000, previous {before:F3} ms, current {after:F3} ms.";
    }

    private static void CheckPrompt(NeuralNPC active, NeuralNPC other)
    {
        const string memories = "<memories>\nAl remembers the player.\r\n\n\n</memories>\n\n";
        const string scene = "Current time: 9.\nCurrent season: Fall.\nCurrent weather: calm.\n"
            + "Current location: Valley: A small hall. There are 3 people in Valley: Aldric, Rosalyn, Al."
            + "\nRosalyn's inventory contains: Alpine tea x 2\nThis is what Rosalyn can see immediately around herself: "
            + "Aldric, silver, Al (wearing a coat, boots (blue).) (wet, cold). It's pitch black in here!"
            + "\nThis is what Rosalyn is currently doing: talking.\n\nThis is the character description of Al, the player's character:\n"
            + "Secret player details.\nA relationship.\n\nThis is the character description of Rosalyn:\n"
            + "Rosalyn met Al earlier. All is well.\n\nPOV: Write in second person present tense from Al's point of view. "
            + "Refrain from writing the dialog of anyone but Rosalyn.";
        var apply = AccessTools.Method(typeof(DialoguePromptTransforms), "ApplyText");
        string Transform(NeuralNPC npc, string text, DialoguePromptTextSection section = DialoguePromptTextSection.Environment) =>
            (string)apply.Invoke(null, new object[] { npc, section, text });
        string original = memories + scene;
        string name = Player.Instance.playerName;
        Player.Instance.playerName = "Al";
        string edited = Transform(active, original);
        Check(edited.StartsWith(memories, StringComparison.Ordinal) && edited.Contains("Rosalyn met Al earlier. All is well.")
            && edited.Contains("Alpine tea"), "Short name preserves memories, inventory and NPC biography");
        Check(edited.Contains("There are 2 people in Valley: Aldric, Rosalyn.") &&
            edited.Contains("herself: Aldric, silver. It's pitch black") && !edited.Contains("boots"),
            "Removal keeps other people, objects, lighting and corrected count");
        Check(!edited.Contains("Secret player") && !edited.Contains("A relationship") &&
            edited.Contains("third person") && edited.Contains("anyone but Rosalyn"), "Live player block and POV");
        Check(Transform(other, original) == original &&
              Transform(active, original, DialoguePromptTextSection.WorldLore) == original, "Unrelated NPC and lore untouched");
        Check(Transform(active, scene.Replace("3 people in Valley: Aldric, ", "2 people in Valley: ")
            .Replace("Aldric, silver, ", "")).Contains("There is 1 person in Valley: Rosalyn."), "Two-person zone count");
        Check(Transform(active, memories + scene.Replace("\n", "\r\n")) == memories +
            edited.Substring(memories.Length).Replace("\n", "\r\n"), "Windows line breaks preserve memory prefix");
        Check(Transform(active, scene.Replace("Aldric, silver, ", "")).Contains("herself: nothing else. It's pitch black"),
            "Only visible object was the player");
        Player.Instance.playerName = name;
    }

    private static IEnumerator CheckPortraits(NeuralNPC a, NeuralNPC b)
    {
        var image = Field<Image>(Box, "playerImage");
        var asset = new CustomContentDefinition_PlayerCharacter();
        asset.assets.dialogSpriteScale = 0.7f;
        asset.assets.dialogSpriteOffsetX = -98;
        asset.assets.dialogSpriteOffsetY = 54;
        CustomContentDefinition_PlayerCharacter.loaded["ObserverTest"] = asset;
        var key = a.GetFinalName();
        CustomContentDefinition_NPC.loaded.TryGetValue(key, out var original);
        var definition = new CustomContentDefinition_NPC
            { enabled = true, overrideExisting = true, customPlayerCharacterDefinitionName = "ObserverTest" };
        CustomContentDefinition_NPC.loaded[key] = definition;
        b.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        Check(image.rectTransform.localPosition == new Vector3(-98, 54, 0) &&
            Mathf.Approximately(image.rectTransform.localScale.x, 0.7f), "Custom player-side metadata applied");
        definition.overrideExisting = false;
        b.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        Check(Mathf.Approximately(image.rectTransform.localPosition.x, 177f - a.dialogSpriteOffset.x),
            "Inactive character override ignored");
        if (original == null) CustomContentDefinition_NPC.loaded.Remove(key);
        else CustomContentDefinition_NPC.loaded[key] = original;
        CustomContentDefinition_PlayerCharacter.loaded.Remove("ObserverTest");
        var sprite = Field<Sprite>(a, "dialogSprite");
        Set(a, "dialogSprite", b.GetDialogSprite());
        b.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        Check(image.rectTransform.localScale.x == 0f, "Shared art cannot duplicate the right portrait");
        Set(a, "dialogSprite", sprite);
        b.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant);
        yield return Ready();
        Check(image.rectTransform.localScale.x != 0f && Left == sprite, "Distinct art returns when available");
    }

    private static IEnumerator Exercise()
    {
        while (!Player.Instance || !MainMenuUI.Instance || !WorldInfoManager.Instance || NeuralNPC.neuralNPCs.Count < 3)
            yield return null;
        var menu = MainMenuUI.Instance;
        while (!menu.GetComponent<CanvasGroup>().interactable || Field<List<string>>(menu, "customContentErrors") != null)
            yield return null;
        Field<Button>(menu, "newGameButton").onClick.Invoke();
        Field<TMP_InputField>(menu, "nameInputField").text = "Rowan";
        Field<Button>(menu, "finishButton").onClick.Invoke();
        while (menu.IsOpen() || BlackScreen.Instance.IsActive()) yield return null;
        for (int i = 0; i < 20; i++) yield return null;
        if (Box.isOpen) Box.CloseBox();
        var player = Player.Instance;
        var a = NeuralNPC.neuralNPCs[NPCName.Darian];
        var b = NeuralNPC.neuralNPCs[NPCName.Rosalyn];
        var c = NeuralNPC.neuralNPCs[NPCName.Aldric];
        foreach (var npc in new[] { a, b, c })
        {
            npc.GetComponent<NPCRoutineExecutor>().currentRoutine = NPCRoutineLibrary.GetNPCRoutine(8, npc.npcName);
            Set(npc, "dialogSprite", Resources.Load<Sprite>(
                "Sprites/NPC/sprite_npc_" + npc.npcName.ToString().ToLowerInvariant() + "_big"));
            Set(npc, "expressionSprites", new List<Sprite>());
            npc.dialogElements.Clear();
            npc.dialogElements.AddToDialog(SpeakerType.Player, "Earlier words");
        }
        player.worldInventory.inventory.gold = 25;
        var group = NeuralNPC.multiDialogParticipants = new List<NeuralNPC> { a, a };
        Show(a);
        yield return Ready();
        StepAway();
        Check(!Away && Row("Step Away") == null, "Duplicates do not qualify");
        group[1] = b;
        NeuralNPC.initialMultiDialogParticipants = group.ToList();
        Box.DisplayText("Form", text => { }, new List<UpperButtonOption>());
        yield return Ready();
        Check(Row("Step Away") == null, "Foreign form has no observer action");
        Show(a, b);
        yield return Ready();
        Check(Row("Step Away")?.interactable == true, "Step Away is enabled on Continue");
        Show(a);
        yield return Ready();
        InputField.text = "*gives 3 gold*";
        Row("Step Away").onClick.Invoke();
        yield return Ready();
        Check(Away && generated == b && Label(Talk) == "Continue" && Row("Interrupt") != null, "Step Away via real menu");
        Check(Left == a.GetDialogSprite() && Right == b.GetDialogSprite() && Left != Right, "Two distinct portraits");
        var position = Field<Image>(Box, "playerImage").rectTransform.localPosition;
        Check(Mathf.Approximately(position.x, 177f - a.dialogSpriteOffset.x) &&
            Mathf.Approximately(position.y, a.dialogSpriteOffset.y), "Converted player-side coordinates");
        Check(a.dialogElements[0].contents == "Earlier words" && a.dialogElements[1].contents.Contains("stepped away") &&
            a.dialogElements.Count == 3 && sawSpeech && sawBoundary, "Preserve history and leave speech last during actions");
        CheckPrompt(b, c);
        player.characterDescription = "Observer private character details";
        InferenceServerSetupHandler.Instance.activeModelDefinition = InferenceServerSetupHandler.Instance.apiDefinition;
        b.AddMemory("Rowan shared an older memory.");
        var combined = b.GetCombinedPrompt(b.dialogElements, false);
        while (!combined.IsCompleted) yield return null;
        string prompt = combined.GetAwaiter().GetResult();
        Check(prompt.Contains("Rowan: Earlier words") && prompt.Contains("Rowan shared an older memory.")
            && prompt.Contains("Rowan stepped away") && prompt.Contains("third person")
            && !prompt.Contains("Observer private character details") && !prompt.Contains("Rowan ("),
            "Native combined prompt keeps old speech and memory, excludes current player details");
        yield return CheckPortraits(a, b);
        MeasureIdle();
        denied = true;
        Box.EndDialog();
        denied = false;
        Check(Away && Box.isOpen && a.dialogElements.Count == 3, "Denied Leave keeps observer and history");
        Talk.interactable = false;
        Box.SendInput();
        Talk.interactable = true;
        Check(requests == 1 && Away, "Blocked Continue cannot advance");
        Box.SendInput();
        Box.SendInput();
        yield return Ready();
        Check(generated == a && requests == 2 && sawBoundary && sawSpeech && a.dialogElements.Count == 5,
            "Continue generates once, with boundary only when committed");
        Check(!Field<bool>(Box, "playerInputAnything") && player.worldInventory.inventory.gold == 25
            && a.dialogElements.Count(e => e.speakerType == SpeakerType.Player) == 1, "No payments, player flag or extra player turn");
        if (File.Exists(FileName("test-actor")))
        {
            group.Insert(1, c);
            Row("Impersonate").onClick.Invoke();
            yield return Ready();
            var choices = Field<GameObject>(GenericListUI.Instance, "instanceRoot").GetComponentsInChildren<Button>(true);
            Check(!choices.Any(row => Label(row) == "Hayden"), "Picker excludes absent NPC");
            choices.Last(row => Label(row) == b.GetFinalName()).onClick.Invoke();
            yield return Ready();
            Check(Label(Talk) == "Speak as Rosalyn" && Left == b.GetDialogSprite() && Right == a.GetDialogSprite(),
                "Selected actor uses one portrait and receives input");
            int prior = requests;
            InputField.text = "   ";
            Box.SendInput();
            Check(requests == prior && DialogueInputActors.CurrentNpc == b, "Blank input retains the actor");
            InputField.text = "*gives 3 gold*";
            Box.SendInput();
            yield return Ready();
            Check(Away && generated == a && requests == prior + 1 && player.worldInventory.inventory.gold == 25 &&
                a.dialogElements.Any(line => line.speakerType == SpeakerType.NPC && line.contents.Contains("3 gold")),
                "Impersonation advances to another NPC without charging the player");
            Check(Left == b.GetDialogSprite() && Right == a.GetDialogSprite(),
                $"Actor remains visible for the reply in a trio (left {Left?.name}, right {Right?.name})");
            group.Remove(c);
        }
        Row("Interrupt").onClick.Invoke();
        yield return Ready();
        Check(!Away && Label(Talk) == "Talk" && Left == player.GetDialogSprite() &&
            InputField.text == "*gives 3 gold*" && a.dialogElements.Last().contents.Contains("returned"),
            "Interrupt restores player draft, presence and portrait");
        Check(Row("Step Away")?.interactable == true && Row("Interrupt") == null, "Step Away immediately available again");
        combined = a.GetCombinedPrompt(a.dialogElements, false);
        while (!combined.IsCompleted) yield return null;
        prompt = combined.GetAwaiter().GetResult();
        Check(prompt.Contains("Observer private character details") && prompt.Contains("second person"),
            "Interrupt restores native combined prompt");
        InputField.text = "";
        group.Add(c);
        Show(a, b);
        yield return Ready();
        afterActions = () => group.Remove(c);
        StepAway();
        afterActions = null;
        yield return Ready();
        Check(Away && Label(Talk) == "Continue" && group.Count == 2, "Queued departure retains remaining pair");
        Box.SendInput();
        yield return Ready();
        Check(generated == a && Away, "Replaced departed speaker");
        var history = a.dialogElements;
        Set(a, "debug_compressEarly", true);
        InferenceServerSetupHandler.Instance.client = new KoboldClient("http://127.0.0.1:1");
        Task prune = (Task)AccessTools.Method(typeof(NeuralNPC), "CheckMemoryCompression").Invoke(a, new object[] { false });
        while (!prune.IsCompleted) yield return null;
        prune.GetAwaiter().GetResult();
        Check(tokenChecks > 1 && history.First(e => e.speakerType != SpeakerType.NewDialogMarker).speakerType == SpeakerType.System
            && history.Last().speakerType == SpeakerType.NPC, "Native high-token pruning keeps a usable NPC exchange");
        group.Remove(b);
        yield return Ready();
        Check(!Away && Label(Talk) == "Talk" && Left == player.GetDialogSprite(), "Single remaining NPC restores player controls");
        group.Add(b);
        Show(a);
        yield return Ready();
        afterActions = () => group.Remove(a);
        StepAway();
        afterActions = null;
        yield return Ready();
        Check(!Away && Label(Talk) == "Talk" && Left == player.GetDialogSprite() && Row("Interrupt") == null,
            $"Queued speaker removed during typewriter (away {Away}, label {Label(Talk)}, player portrait " +
            $"{Left == player.GetDialogSprite()}, interrupt {Row("Interrupt") != null})");
        group.Insert(0, a);
        var original = b.dialogElements;
        b.dialogElements = a.dialogElements;
        int departures = a.dialogElements.Count(line => line.contents.Contains("stepped away"));
        Show(a);
        yield return Ready();
        StepAway();
        yield return Ready();
        Check(Away && a.dialogElements.Count(line => line.contents.Contains("stepped away")) == departures + 1,
            "Shared history records one departure");
        Box.StopContinueOnlyMode();
        yield return Ready();
        Check(!Away && a.dialogElements.Last().contents.Contains("returned") &&
            !a.dialogElements[a.dialogElements.Count - 2].contents.Contains("returned"), "Shared history records one return");
        b.dialogElements = original;
        group.Add(c);
        Show(a);
        yield return Ready();
        StepAway();
        yield return Ready();
        group.Remove(b);
        yield return Ready();
        Check(Away && Left == c.GetDialogSprite() && Right == a.GetDialogSprite(),
            "The last speaker left and the two remaining portraits took over");
        Box.SendInput();
        yield return Ready();
        Check(Away && generated == c, "The queued respondent remains next when the last speaker leaves");
        int size = a.dialogElements.Count;
        Box.CloseBox();
        Check(!Away && a.dialogElements.Count == size, "Close cleans up without inventing a return");
        group[1] = b;
        Show(a);
        yield return Ready();
        StepAway();
        yield return Ready();
        NeuralNPC.multiDialogParticipants = new List<NeuralNPC> { a, b };
        yield return null;
        yield return null;
        Check(!Away, "Replacement group invalidates old state");
        Box.CloseBox();
    }
}

public sealed class Runner : MonoBehaviour { }
