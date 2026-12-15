using HarmonyLib;
using UnityEngine;

namespace ConversationObserver;

internal static partial class ConversationObserverController
{
    private static readonly AccessTools.FieldRef<NeuralNPC, Sprite> Portrait =
        AccessTools.FieldRefAccess<NeuralNPC, Sprite>("dialogSprite");
    private static NeuralNPC portraitActor;
    private static NeuralNPC authored;
    private static NeuralNPC counterpart;
    private static DialogBox pendingRefresh;
    private static bool restoring;

    private static void RefreshPortrait(DialogBox dialog, bool restore)
    {
        var active = NeuralNPC.currentActiveDialogNeuralNPC;
        if (active == null || dialog.endDialogQueued) return;
        if (dialog.playerSwitchAnimationPlaying || dialog.npcSwitchAnimationPlaying)
        {
            // StartNPCMode silently ignores requests during an existing switch.
            pendingRefresh = dialog;
            return;
        }
        restoring = restore;
        try { active.DoStartNPCMode(DialogBox.SpriteSwitchMode.Instant); }
        finally { restoring = false; }
    }

    internal static void ApplyPortrait(DialogBox dialog, Sprite right, ref Sprite left,
        ref float scale, ref Vector2 offset, ref DialogBox.SpriteSwitchMode mode)
    {
        if (restoring && Player.Instance != null)
        {
            // Older input providers can retain their last authored portrait after ClearAll.
            left = Player.Instance.cacheProtectedSprite;
            scale = Player.Instance.dialogSpriteScale;
            offset = Player.Instance.dialogSpriteOffset;
            return;
        }
        if (!Observing || dialog != box) return;
        var speaker = NeuralNPC.currentActiveDialogNeuralNPC;
        if (!Member(speaker)) return;
        if (dialog.playerSwitchAnimationPlaying || dialog.npcSwitchAnimationPlaying)
            pendingRefresh = dialog;

        portraitActor = CurrentActor();
        counterpart = null;
        // The provider consumes its selection before drawing the response.
        // Keep the author visible for that response, including in larger groups.
        var preferred = portraitActor != null ? portraitActor : Member(authored) ? authored : null;
        for (int i = -1; i < group.Count; i++)
        {
            var npc = i < 0 ? preferred : group[i];
            if (npc == null || npc == speaker || (i >= 0 && npc == preferred)
                || Portrait(npc) == null) continue;
            var sprite = npc.GetDialogSprite();
            if (sprite == null || sprite == right) continue;
            counterpart = npc;
            left = sprite;
            Placement(npc, out scale, out offset);
            return;
        }

        // A missing or shared sprite must not reveal the player. A zero-sized
        // image also avoids a null texture in Silverpine's crossfade shader.
        scale = 0f;
        mode = DialogBox.SpriteSwitchMode.Instant;
    }

    private static void Placement(NeuralNPC npc, out float scale, out Vector2 offset)
    {
        // Match Silverpine's own lookup. Disabled definitions and vanilla
        // characters with an inactive custom override use their normal offsets.
        if (CustomContentDefinition_NPC.loaded.TryGetValue(npc.GetFinalName(), out var definition)
            && definition.enabled && (npc.IsCustomNPC() || definition.overrideExisting)
            && !string.IsNullOrWhiteSpace(definition.customPlayerCharacterDefinitionName)
            && CustomContentDefinition_PlayerCharacter.loaded.TryGetValue(
                definition.customPlayerCharacterDefinitionName, out var character)
            && character.assets != null)
        {
            var assets = character.assets;
            scale = assets.dialogSpriteScale;
            offset = new Vector2(assets.dialogSpriteOffsetX, assets.dialogSpriteOffsetY);
            return;
        }

        scale = npc.dialogSpriteScale;
        offset = new Vector2(177f - npc.dialogSpriteOffset.x, npc.dialogSpriteOffset.y);
    }
}

[HarmonyPatch(typeof(DialogBox), nameof(DialogBox.StartNPCMode))]
internal static class AwayPortraitPatch
{
    [HarmonyAfter("salt.silverpine.dialogueimpersonator")]
    private static void Prefix(DialogBox __instance, Sprite npcSprite, ref Sprite playerSprite,
        ref float playerSpriteScale, ref Vector2 playerSpriteOffset, ref DialogBox.SpriteSwitchMode spriteSwitchMode)
    {
        ConversationObserverController.ApplyPortrait(__instance, npcSprite, ref playerSprite,
            ref playerSpriteScale, ref playerSpriteOffset, ref spriteSwitchMode);
    }
}
