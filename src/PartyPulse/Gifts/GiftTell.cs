using System;
using System.Linq;
using System.Text;

namespace PartyPulse.Gifts;

internal static class GiftTell
{
    // The recipient is captured from the saved trade. Never use <t> after
    // the asynchronous save, since the player may have targeted someone else.
    public static bool TryBuild(GiftRecipient recipient, string text, out string? command)
    {
        command = null;
        if (string.IsNullOrWhiteSpace(text))
            return true;

        var names = recipient.CharacterName.Split(' ');
        if (names.Length != 2 || names.Any(part => part.Length == 0 ||
                !part.All(c => char.IsLetter(c) || c is '-' or '\'')) ||
            recipient.WorldName.Length == 0 || !recipient.WorldName.All(char.IsLetterOrDigit) ||
            text.Any(c => char.IsControl(c) || c is '\u2028' or '\u2029'))
            return false;

        var line = $"/tell {recipient.CharacterName}@{recipient.WorldName} {text.Trim()}";
        if (Encoding.UTF8.GetByteCount(line) > 180)
            return false;
        command = line;
        return true;
    }
}
