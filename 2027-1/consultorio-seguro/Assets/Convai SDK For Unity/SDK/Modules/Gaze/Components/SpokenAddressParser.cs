using System;
using System.Collections.Generic;
using Convai.Domain.Models;

namespace Convai.Modules.Gaze.Components
{
    /// <summary>Who a line of a group conversation speaks to, as its own words say.</summary>
    internal enum SpokenAddressKind
    {
        None,
        Member,
        Player,
        Everyone
    }

    /// <summary>The addressee a line names, and the member it names when that is a member.</summary>
    internal readonly struct SpokenAddress
    {
        internal SpokenAddress(SpokenAddressKind kind, string membershipId)
        {
            Kind = kind;
            MembershipId = membershipId;
        }

        internal SpokenAddressKind Kind { get; }
        internal string MembershipId { get; }
    }

    /// <summary>
    ///     Finds the person a character's line calls by name: "Ryan, what do you think?", "What about you,
    ///     Ryan?", "Hey everyone, listen." A name merely mentioned ("Ryan told me", "Ryan's idea") addresses
    ///     nobody.
    /// </summary>
    /// <remarks>
    ///     <para>
    ///         A vocative is a known name set off by punctuation: at the start of a sentence (after an
    ///         interjection such as "Hey" or "Well") followed by a comma, "!", "?", ":" or a dash, or at the end
    ///         of a sentence after a comma. Capitals prove nothing at the start of a sentence ("Will you…", "May
    ///         I…"), so the punctuation is required there. A name followed by a comma and then another name, "and"
    ///         or "or" starts a list ("Ryan, Elena and I…"), not an address, and so does a name that ends a list.
    ///     </para>
    ///     <para>
    ///         Names are matched case-sensitively and as whole words: each member's Character Name, its first
    ///         word when no other member shares it, the group's aliases for the member, and the player's display
    ///         name when one was set (never the "You" placeholder). A name two people share addresses nobody, and
    ///         the speaker's own names are never an address. "Everyone" and "everybody" set off the same way address
    ///         the whole group, and so does a sentence with a plural "you" ("What do you all think?", "both of
    ///         you") that calls nobody by name: in live group conversations the service named "everyone" for exactly
    ///         such lines, but only once they had ended.
    ///     </para>
    ///     <para>
    ///         A sentence is read whole once it has ended, or the text is final, since a streaming reply can still
    ///         turn ", Ryan" into ", Ryan's idea". A "?" or "!" ends a sentence even at the end of streaming text;
    ///         a "." there waits for what follows ("Dr."). A sentence still arriving is read only for a name that
    ///         opens it, once the word after its comma is whole ("Ryan, let's…" but not yet "Ryan, Ad…"): live,
    ///         a reply's text stays open until the reply completes, and an address in its last sentence would
    ///         otherwise wait for the end of the line. The first sentence that calls exactly
    ///         one addressee decides the line; a sentence that calls two different ones decides nothing. The rules
    ///         are written for English.
    ///     </para>
    /// </remarks>
    internal sealed class SpokenAddressParser
    {
        // Latin sentence ends end a sentence only before whitespace or at the end of a final text, as in
        // SpokenLineProjector; the other scripts' ends and the closing marks are the SDK's shared ones.
        private const string LatinSentenceEnds = ".!?;…";
        private const string AfterOpeningVocative = ",!?:—–";
        private const string Dashes = "—–-";
        private const string PlayerId = "\u0001player";
        private const string EveryoneId = "\u0001everyone";

        private static readonly string[] Interjections =
        {
            "Hey", "Hi", "Hello", "Oh", "Okay", "OK", "Ok", "So", "Well", "And", "But", "Now", "Alright", "All right",
            "Right", "Yes", "Yeah", "No", "Look", "Listen", "Thanks", "Thank you", "Sorry", "Come on"
        };

        private static readonly string[] ListWords = { "and", "or", "&" };

        private static readonly string[] GroupYou =
        {
            "you all", "all of you", "you both", "both of you", "you two", "you three", "you guys", "y'all"
        };

        // Longest first, so "Alex Chen" is matched before "Alex". A null owner marks a name two people share.
        private readonly List<KeyValuePair<string, string>> _names = new();

        internal SpokenAddressParser() => Clear();

        /// <summary>Forgets every member's and the player's names.</summary>
        internal void Clear()
        {
            _names.Clear();
            AddName("everyone", EveryoneId);
            AddName("everybody", EveryoneId);
        }

        /// <summary>Adds a member's names: its Character Name, that name's first word, and its aliases.</summary>
        internal void AddMember(string membershipId, string characterName, IReadOnlyList<string> aliases)
        {
            if (string.IsNullOrEmpty(membershipId)) return;

            AddPersonNames(membershipId, characterName);
            if (aliases == null) return;
            for (int i = 0; i < aliases.Count; i++) AddName(aliases[i], membershipId);
        }

        /// <summary>Adds the player's display name, unless it is blank or the "You" placeholder.</summary>
        internal void SetPlayer(string displayName)
        {
            if (PlayerDisplayName.IsAuthored(displayName)) AddPersonNames(PlayerId, displayName);
        }

        /// <summary>
        ///     The addressee <paramref name="text" /> calls, read as <paramref name="speakerMembershipId" />'s words;
        ///     <see cref="SpokenAddressKind.None" /> when it calls nobody yet.
        /// </summary>
        internal SpokenAddress Find(string text, string speakerMembershipId, bool textIsFinal)
        {
            if (string.IsNullOrEmpty(text)) return default;

            int start = 0;
            while (start < text.Length)
            {
                int end = SentenceEnd(text, start, textIsFinal);
                // A sentence still arriving can already open with a name: "Ryan, let's…" stays an address
                // whatever follows, while a name at its end can still become "Ryan's".
                if (end < 0)
                {
                    string opening = OpeningVocative(text, start, text.Length, speakerMembershipId, open: true);
                    return opening != null ? ToAddress(opening) : default;
                }

                string owner = AddresseeOf(text, start, end, speakerMembershipId);
                if (owner != null) return ToAddress(owner);
                start = end;
            }

            return default;
        }

        private void AddPersonNames(string owner, string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return;

            name = name.Trim();
            AddName(name, owner);
            int space = name.IndexOf(' ');
            if (space > 0) AddName(name.Substring(0, space), owner);
        }

        private void AddName(string name, string owner)
        {
            if (string.IsNullOrWhiteSpace(name)) return;

            name = name.Trim();
            for (int i = 0; i < _names.Count; i++)
            {
                if (!string.Equals(_names[i].Key, name, StringComparison.Ordinal)) continue;
                if (_names[i].Value != owner) _names[i] = new KeyValuePair<string, string>(name, null);
                return;
            }

            int at = 0;
            while (at < _names.Count && _names[at].Key.Length >= name.Length) at++;
            _names.Insert(at, new KeyValuePair<string, string>(name, owner));
        }

        private static SpokenAddress ToAddress(string owner) => owner switch
        {
            PlayerId => new SpokenAddress(SpokenAddressKind.Player, null),
            EveryoneId => new SpokenAddress(SpokenAddressKind.Everyone, null),
            _ => new SpokenAddress(SpokenAddressKind.Member, owner)
        };

        // The end of the sentence that starts at start, past its closing marks; -1 while it has not ended.
        private static int SentenceEnd(string text, int start, bool textIsFinal)
        {
            for (int i = start; i < text.Length; i++)
            {
                char c = text[i];
                bool latin = LatinSentenceEnds.IndexOf(c) >= 0;
                if (!latin && SentencePunctuation.OtherSentenceEnds.IndexOf(c) < 0) continue;

                int end = i + 1;
                while (end < text.Length && SentencePunctuation.ClosingMarks.IndexOf(text[end]) >= 0) end++;
                if (!latin || end < text.Length && char.IsWhiteSpace(text[end])) return end;
                // "?" and "!" end no abbreviation or number, so they end a sentence even at the end of streaming
                // text; a "." there may be "Dr." and waits for what follows.
                if (end == text.Length) return textIsFinal || c == '?' || c == '!' ? end : -1;
            }

            return textIsFinal && start < text.Length ? text.Length : -1;
        }

        // The single addressee the sentence [start, end) calls, or null.
        private string AddresseeOf(string text, int start, int end, string speaker)
        {
            string opening = OpeningVocative(text, start, end, speaker);
            string closing = ClosingVocative(text, start, end, speaker);
            if (opening != null && closing != null && opening != closing) return null;
            return opening ?? closing ?? (SpeaksToTheGroup(text, start, end) ? EveryoneId : null);
        }

        // "What do you all think?": a plural "you" speaks to the whole group, as the service's own "everyone" says.
        private static bool SpeaksToTheGroup(string text, int start, int end)
        {
            foreach (string phrase in GroupYou)
                for (int at = start; at + phrase.Length <= end; at++)
                    if (WordAt(text, at, end, phrase, StringComparison.OrdinalIgnoreCase))
                        return true;
            return false;
        }

        // open: the sentence is still arriving, so a comma decides only once the word after it is whole.
        private string OpeningVocative(string text, int start, int end, string speaker, bool open = false)
        {
            int at = SkipSpace(text, start, end);
            // An interjection may come first, with or without its own comma: "Hey Ryan," "Well, Ryan,".
            foreach (string word in Interjections)
            {
                if (!WordAt(text, at, end, word, StringComparison.OrdinalIgnoreCase)) continue;
                int next = SkipSpace(text, at + word.Length, end);
                if (next < end && text[next] == ',') next = SkipSpace(text, next + 1, end);
                at = next;
                break;
            }

            if (!TryNameAt(text, at, end, out string owner, out int length)) return null;
            int after = at + length;
            // Set off by a mark right after the name, or by a dash after a space: "Ryan, …", "Ryan — …".
            int mark = SkipSpace(text, after, end);
            bool setOff = after < end && AfterOpeningVocative.IndexOf(text[after]) >= 0 ||
                          mark > after && mark < end && Dashes.IndexOf(text[mark]) >= 0;
            if (!setOff) return null;
            if (open && text[after] == ',')
            {
                // "Ryan, Ad" may yet be "Ryan, Adrian and I": wait until the next word has ended.
                int next = SkipSpace(text, after + 1, end);
                int word = next;
                while (word < end && IsWordCharacter(text[word])) word++;
                if (word == next || word >= text.Length) return null;
            }

            // "Ryan, Elena and I…" is a list.
            if (text[after] == ',' && StartsList(text, SkipSpace(text, after + 1, end), end)) return null;
            return Accept(owner, speaker);
        }

        private string ClosingVocative(string text, int start, int end, string speaker)
        {
            // Step back over the sentence end, closing marks and any trailing space to the last word.
            int last = end - 1;
            while (last >= start && (char.IsWhiteSpace(text[last]) || IsEndPunctuation(text[last]))) last--;
            if (last < start) return null;

            foreach (KeyValuePair<string, string> name in _names)
            {
                int at = last - name.Key.Length + 1;
                if (at <= start || !WordAt(text, at, last + 1, name.Key, StringComparison.Ordinal) &&
                    !(name.Value == EveryoneId && WordAt(text, at, last + 1, name.Key, StringComparison.OrdinalIgnoreCase)))
                    continue;

                int comma = at - 1;
                while (comma > start && text[comma] == ' ') comma--;
                if (text[comma] != ',') return null;
                // "…with Adrian, Ryan." and "…Adrian, and Ryan." end a list.
                int previous = comma - 1;
                while (previous > start && text[previous] == ' ') previous--;
                if (previous >= start && EndsWithName(text, start, previous + 1)) return null;
                return Accept(name.Value, speaker);
            }

            return null;
        }

        private static string Accept(string owner, string speaker) =>
            owner != null && owner != speaker ? owner : null;

        private bool TryNameAt(string text, int at, int end, out string owner, out int length)
        {
            foreach (KeyValuePair<string, string> name in _names)
            {
                bool match = WordAt(text, at, end, name.Key, StringComparison.Ordinal) ||
                             name.Value == EveryoneId &&
                             WordAt(text, at, end, name.Key, StringComparison.OrdinalIgnoreCase);
                if (!match) continue;

                owner = name.Value;
                length = name.Key.Length;
                return true;
            }

            owner = null;
            length = 0;
            return false;
        }

        private bool StartsList(string text, int at, int end)
        {
            foreach (string word in ListWords)
                if (WordAt(text, at, end, word, StringComparison.OrdinalIgnoreCase))
                    return true;
            return TryNameAt(text, at, end, out string owner, out _) && owner != EveryoneId;
        }

        private bool EndsWithName(string text, int start, int end)
        {
            foreach (string word in ListWords)
                if (end - word.Length >= start && WordAt(text, end - word.Length, end, word, StringComparison.OrdinalIgnoreCase))
                    return true;
            foreach (KeyValuePair<string, string> name in _names)
                if (name.Value != EveryoneId && end - name.Key.Length >= start &&
                    WordAt(text, end - name.Key.Length, end, name.Key, StringComparison.Ordinal))
                    return true;
            return false;
        }

        // Whether word stands at [at, at + word.Length) as a whole word inside [.., end).
        private static bool WordAt(string text, int at, int end, string word, StringComparison comparison)
        {
            int after = at + word.Length;
            return at >= 0 && after <= end &&
                   (at == 0 || !IsWordCharacter(text[at - 1])) &&
                   (after == text.Length || !IsWordCharacter(text[after])) &&
                   string.Compare(text, at, word, 0, word.Length, comparison) == 0;
        }

        private static bool IsWordCharacter(char c) => char.IsLetterOrDigit(c) || c == '\'' || c == '’' || c == '-';

        private static bool IsEndPunctuation(char c) =>
            LatinSentenceEnds.IndexOf(c) >= 0 || SentencePunctuation.OtherSentenceEnds.IndexOf(c) >= 0 ||
            SentencePunctuation.ClosingMarks.IndexOf(c) >= 0;

        private static int SkipSpace(string text, int at, int end)
        {
            while (at < end && char.IsWhiteSpace(text[at])) at++;
            return at;
        }
    }
}
