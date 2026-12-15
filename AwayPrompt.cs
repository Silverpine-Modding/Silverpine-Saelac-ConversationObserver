using System;
using System.Text;

namespace ConversationObserver;

internal static class AwayPrompt
{
    private const string Time = "Current time: ";
    private const string Location = "\nCurrent location: ";
    private const string Description = "This is the character description of ";
    private const string People = " There are ";
    private const StringComparison Exact = StringComparison.Ordinal;

    internal static string Transform(string text, string player, string npc)
    {
        if (string.IsNullOrEmpty(text) || string.IsNullOrWhiteSpace(player)) return text;

        // Everything before the live time/season/weather header is memory or
        // event knowledge. Never search it for names or normalize its whitespace.
        int location = text.LastIndexOf(Location, Exact);
        if (location < 0) return text;
        int start = text.LastIndexOf("\n" + Time, location, Exact);
        if (start < 0 && !text.StartsWith(Time, Exact)) return text;
        string newline = location > 0 && text[location - 1] == '\r' ? "\r\n" : "\n";
        int visible = text.IndexOf("\nThis is what " + npc + " can see immediately around ", location, Exact);
        if (visible < 0) return text;

        // Make edits from right to left. All offsets refer to the original text.
        var result = new StringBuilder(text);
        string pov = "POV: Write in second person present tense from " + player + "'s point of view.";
        int point = text.LastIndexOf(pov, Exact);
        if (point > visible)
            result.Remove(point, pov.Length).Insert(point,
                "POV: Write in third person present tense. Only the remaining NPCs are present. "
                + "They speak to each other and do not address or wait for anyone absent.");

        string heading = newline + newline + Description;
        string begin = heading + player + ", the player's character:" + newline;
        int block = text.IndexOf(begin, visible, Exact);
        if (block >= 0)
        {
            int end = text.IndexOf(heading + npc + ":" + newline, block + begin.Length, Exact);
            if (end >= 0) result.Remove(block, end - block);
        }
        RemoveVisiblePlayer(result, text, visible, player);
        RemoveFromHeadcount(result, text, location, visible, player);
        return result.ToString();
    }

    private static void RemoveVisiblePlayer(StringBuilder result, string text, int visible, string player)
    {
        // Silverpine appends the player last. Their parenthesized equipment and
        // status details can contain commas, periods and additional parentheses.
        int end = text.IndexOf('\n', visible + 1);
        if (end < 0) end = text.Length;
        if (text[end - 1] == '\r') end--;
        int list = text.IndexOf("self: ", visible, end - visible, Exact);
        if (list < 0) return;
        list += "self: ".Length;
        const string dark = " It's pitch black in here!";
        if (end - list >= dark.Length && string.CompareOrdinal(text, end - dark.Length, dark, 0, dark.Length) == 0)
            end -= dark.Length;
        if (end <= list || text[end - 1] != '.') return;
        end--;
        string marker = player + " (";
        int entry = text.LastIndexOf(marker, end, end - list + 1, Exact);
        if (entry < 0 || text[end - 1] != ')') return;
        if (entry == list)
            result.Remove(list, end - list).Insert(list, "nothing else");
        else if (entry >= list + 2 && text[entry - 2] == ',' && text[entry - 1] == ' ')
            result.Remove(entry - 2, end - entry + 2);
    }

    private static void RemoveFromHeadcount(StringBuilder result, string text, int location, int visible, string player)
    {
        // MapZone lists the player last, before the optional inventory line.
        int end = text.IndexOf('\n', location + 1, visible - location);
        if (end < 0) return;
        if (text[end - 1] == '\r') end--;
        string suffix = ", " + player + ".";
        if (end - location < suffix.Length ||
            string.CompareOrdinal(text, end - suffix.Length, suffix, 0, suffix.Length) != 0) return;
        int sentence = text.LastIndexOf(People, end, end - location, Exact);
        if (sentence < 0) return;
        int countStart = sentence + People.Length;
        int countEnd = text.IndexOf(" people in ", countStart, end - countStart, Exact);
        if (countEnd < 0 || !int.TryParse(text.Substring(countStart, countEnd - countStart), out int count)
            || count < 2) return;
        result.Remove(end - suffix.Length, suffix.Length - 1);
        if (count == 2)
            result.Remove(sentence, countEnd + " people".Length - sentence).Insert(sentence, " There is 1 person");
        else
            result.Remove(countStart, countEnd - countStart).Insert(countStart, count - 1);
    }
}
