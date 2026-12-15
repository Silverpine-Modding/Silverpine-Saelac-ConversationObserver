# Conversation Observer

A BepInEx plugin for Silverpine that adds **Step Away** to conversations with
at least two distinct NPCs. It requires Modding Tools 1.9.3 or later.

## Use

1. Start a multi-NPC conversation.
2. Open the conversation action menu and choose **Step Away**. This also works
   when the dialogue button says **Continue**.
3. Use **Continue** to let the NPCs speak to each other. The player is removed
   from next-speaker selection and from the scene instructions.
4. Choose **Interrupt** to bring the player back and restore any unsent player
   draft. You can step away again immediately.

If a queued NPC leaves, another remaining NPC can take the turn. If fewer than
two NPCs remain, normal player controls return automatically. A blocked
**Leave** keeps you away. Closing the dialogue ends observation without adding
a return message.

Automatic NPC turns add a hidden system message when the next reply starts.
This keeps Silverpine's history pruning valid during long NPC-only exchanges
and lets expressions, translation, and actions read the most recent speech.

Stepping away preserves the full available conversation history in the prompt,
including earlier player, NPC, and system turns. The departure notice establishes
that the player is no longer present without discarding the prior conversation.
Silverpine's normal context limits, memory compression, and memory retrieval
still apply. Compressed memories and lore are preserved, including references
to earlier interactions with the player.

While away, a Modding Tools prompt transform removes the player's live
description, relationship paragraph, and entries in the zone and visible-object
lists. It asks for third-person narration centered on the remaining NPCs.
Earlier mentions of the player and unrelated scene details stay intact.
**Interrupt** restores normal prompt construction.

While the player is away, the player portrait slot shows a different active
participant from the NPC in the normal NPC slot. The two slots never select the
same NPC. Custom portraits use their original player-side scale and offset
when available. If no distinct portrait is loaded, the player slot stays hidden.

## Optional impersonation support

Conversation Observer does not depend on an impersonation add-on. Add-ons may
register an NPC identity through Modding Tools' `DialogueInputActors` hook. If
one is active, the Continue control becomes **Speak as NPC Name** and accepts a
typed NPC turn without treating it as player input or returning the player to
the conversation. Only members of the current group can speak. The selected
NPC stays visible for the reply, including in larger groups. If that NPC
already occupies the speaker slot, a different NPC appears on the player side.

Salt Dialogue Impersonator 1.4.0 and 1.4.1 support this optional hook.

## Offline checks

In the Silverpine development workspace, run `python Tests/run_smoke.py`
from this project. Add `--with-impersonator` to repeat the checks with the
installed Salt Dialogue Impersonator and Instant Dialogue patcher. The runner
uses the sibling QuitToMainMenu test isolation project, a temporary game copy,
and a separate save directory. It exercises the native UI, group dialogue,
prompt construction and memory pruner with scripted replies and token counts.

## Credits

Created by **Saelac and ChatGPT**.
