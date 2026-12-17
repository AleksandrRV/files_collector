using System.Numerics;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

/// <summary>
/// One include or exclude pattern, compiled once. Matching is equivalent to the regular
/// expression of <see cref="ToRegexPattern"/> applied case-insensitively (culture-invariant)
/// to the whole value:
/// <list type="bullet">
/// <item><c>**/</c> → <c>(?:.*/)?</c> (any leading folders, or none);</item>
/// <item><c>**</c> → <c>.*</c> (anything, across folders);</item>
/// <item><c>*</c> → <c>[^/]*</c> (anything inside one segment);</item>
/// <item><c>?</c> → <c>[^/]</c> (one character inside a segment);</item>
/// <item>everything else is literal.</item>
/// </list>
/// </summary>
/// <remarks>
/// A pattern of ASCII characters (the usual case) is matched by a small automaton without
/// allocations: every state is a bit of a 64-bit mask, so the cost is linear in the length
/// of the value whatever the pattern. A literal prefix, suffix and inner run reject most
/// values before that, and common shapes ("src/**", "*.md", "**/*.json") need no automaton.
/// The value may contain any characters (Cyrillic file names included), except the few that
/// the regular expression treats specially: a line break, and the four non-ASCII letters
/// whose case partner is an ASCII letter (İ, ı, ſ and the Kelvin sign). Such values, patterns
/// with non-ASCII characters and patterns with more than 62 states are matched by the
/// regular expression itself, so the result never depends on the path taken.
/// </remarks>
internal sealed class GlobPattern
{
    private const int MaxStates = 62;

    /// <summary>
    /// Characters that need the regular expression: a line break ("." and "$" treat it
    /// specially) and the non-ASCII letters that match an ASCII letter when case is ignored.
    /// </summary>
    private static readonly System.Buffers.SearchValues<char> SpecialCharacters =
        System.Buffers.SearchValues.Create("\n\u0130\u0131\u017F\u212A");

    private readonly string _normalized;
    private readonly Lazy<Regex> _regex;
    private readonly State[]? _states;
    private readonly ulong[]? _closures;
    private readonly int _acceptState;
    private readonly string _prefix;
    private readonly string _suffix;
    private readonly string _infix;
    private readonly bool _isLiteral;
    private readonly MiddleKind _middle;
    private readonly GlobPattern? _tail;
    private readonly GlobPattern? _asciiApproximation;
    private readonly ulong _acceptsRest;

    private GlobPattern(string normalized)
    {
        _normalized = normalized;
        _regex = new Lazy<Regex>(
            () => new Regex(ToRegexPattern(normalized), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
            LazyThreadSafetyMode.ExecutionAndPublication);

        var tokens = Tokenize(normalized);
        CanMatchWithoutSlash = tokens.All(token => token.Kind != TokenKind.Literal || token.Character != '/');
        CanMatchSlash = tokens.Any(token => token.Kind is TokenKind.AnyText or TokenKind.AnyFolders || token is { Kind: TokenKind.Literal, Character: '/' });
        _prefix = new string(tokens.TakeWhile(token => token.Kind == TokenKind.Literal).Select(token => token.Character).ToArray());
        _isLiteral = _prefix.Length == tokens.Count;
        _suffix = _isLiteral
            ? string.Empty
            : new string(tokens.AsEnumerable().Reverse().TakeWhile(token => token.Kind == TokenKind.Literal).Select(token => token.Character).Reverse().ToArray());

        _infix = _isLiteral ? string.Empty : LongestInnerLiteral(tokens, _prefix.Length, tokens.Count - _suffix.Length);
        _middle = _isLiteral ? MiddleKind.Automaton : ClassifyMiddle(tokens.Skip(_prefix.Length).Take(tokens.Count - _prefix.Length - _suffix.Length).Select(token => token.Kind).ToArray());
        if (!IsAscii(normalized))
        {
            // The regex decides, but most values are rejected first by the same pattern with
            // every non-ASCII letter replaced by "?": such a letter matches only letters of
            // its case class, never "/", so the approximation matches at least what the
            // pattern matches ("Документы/**" needs a "/" after nine other characters).
            var approximation = new GlobPattern(new string(normalized.Select(character => char.IsAscii(character) ? character : '?').ToArray()));
            _asciiApproximation = approximation._states is null ? null : approximation;
        }
        else
        {
            (_states, _closures, _acceptState) = BuildAutomaton(tokens);
            _acceptsRest = GetAcceptsRestMask(_states, _closures, _acceptState);
            if (_states is not null && _middle == MiddleKind.Automaton && tokens.Count > 1 && tokens[0].Kind == TokenKind.AnyFolders)
            {
                // "**/rest" matches when "rest" matches the value from its start or from just
                // after one of its "/": a few anchored checks instead of the automaton. The
                // replacements of ToRegexPattern treat the text after the leading "**/" the
                // same way on its own.
                _tail = new GlobPattern(normalized[3..]);
            }
        }
    }

    /// <summary>A literal "/" in the pattern needs a "/" in the value, so it never matches a bare file name.</summary>
    public bool CanMatchWithoutSlash { get; }

    /// <summary>Only <c>**</c>, <c>**/</c> and a literal "/" match a "/" in the value.</summary>
    public bool CanMatchSlash { get; }

    /// <summary>
    /// The upper-case first character every simple value that matches starts with, or
    /// <c>'\0'</c> when the pattern starts with a wildcard (or takes the regex path).
    /// </summary>
    public char FirstCharacter => _states is not null && _prefix.Length > 0 ? _prefix[0] : '\0';

    /// <summary>The same for the last character.</summary>
    public char LastCharacter => _states is not null && (_isLiteral ? _prefix : _suffix) is { Length: > 0 } end ? end[^1] : '\0';

    /// <summary>Compiles a pattern; <see langword="null"/> for a blank one, which never matches.</summary>
    public static GlobPattern? Create(string pattern)
    {
        ArgumentNullException.ThrowIfNull(pattern);
        return string.IsNullOrWhiteSpace(pattern) ? null : new GlobPattern(RuleSet.NormalizeRelativePath(pattern));
    }

    /// <summary>The regular expression the pattern stands for (the reference behaviour).</summary>
    public static string ToRegexPattern(string normalizedPattern)
    {
        var escapedPattern = Regex.Escape(normalizedPattern);
        escapedPattern = escapedPattern.Replace("\\*\\*/", "(?:.*/)?", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\*\\*", ".*", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\*", "[^/]*", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\?", "[^/]", StringComparison.Ordinal);
        return "^" + escapedPattern + "$";
    }

    /// <summary>True when the whole <paramref name="value"/> matches.</summary>
    public bool IsMatch(string value) => IsMatch(value, IsSimpleValue(value));

    /// <summary>
    /// A value without the special characters can take the fast path: there an ASCII pattern
    /// letter equals only itself in the other case, and a non-ASCII character equals only
    /// itself. A set computes this once per value for all of its patterns.
    /// </summary>
    public static bool IsSimpleValue(ReadOnlySpan<char> value)
    {
        return value.IndexOfAny(SpecialCharacters) < 0;
    }

    /// <param name="value">The whole value to match.</param>
    /// <param name="isSimpleValue">The result of <see cref="IsSimpleValue"/> for <paramref name="value"/>.</param>
    public bool IsMatch(ReadOnlySpan<char> value, bool isSimpleValue)
    {
        if (_states is null || !isSimpleValue)
        {
            if (isSimpleValue && _asciiApproximation is not null && !_asciiApproximation.IsMatch(value, isSimpleValue: true))
            {
                return false;
            }

            return _regex.Value.IsMatch(value);
        }

        // Ascii.EqualsIgnoreCase is false when the value part holds a non-ASCII character,
        // which is right: such a character cannot equal an ASCII pattern letter here.
        if (_isLiteral)
        {
            return System.Text.Ascii.EqualsIgnoreCase(value, _prefix);
        }

        if (value.Length < _prefix.Length + _suffix.Length ||
            !System.Text.Ascii.EqualsIgnoreCase(value[.._prefix.Length], _prefix) ||
            !System.Text.Ascii.EqualsIgnoreCase(value[(value.Length - _suffix.Length)..], _suffix))
        {
            return false;
        }

        var middle = value[_prefix.Length..(value.Length - _suffix.Length)];
        switch (_middle)
        {
            case MiddleKind.Anything:
                return true;
            case MiddleKind.WithoutSlash:
                return !middle.Contains('/');
            case MiddleKind.EmptyOrFolders:
                return middle.IsEmpty || middle[^1] == '/';
        }

        // A run of literal characters must appear as it is; most values fail here.
        if (_infix.Length > 0 && middle.IndexOf(_infix, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return false;
        }

        if (_tail is null)
        {
            return Run(value);
        }

        var start = 0;
        while (true)
        {
            if (_tail.IsMatch(value[start..], isSimpleValue: true))
            {
                return true;
            }

            var separatorIndex = value[start..].IndexOf('/');
            if (separatorIndex < 0)
            {
                return false;
            }

            start += separatorIndex + 1;
        }
    }

    public override string ToString() => _normalized;

    private bool Run(ReadOnlySpan<char> value)
    {
        var states = _states!;
        var closures = _closures!;
        var active = closures[0];
        foreach (var character in value)
        {
            if ((active & _acceptsRest) != 0)
            {
                // A trailing "**" is reached: it takes whatever is left (a simple value has no
                // line break).
                return true;
            }

            var next = 0UL;
            var remaining = active;
            while (remaining != 0)
            {
                var index = BitOperations.TrailingZeroCount(remaining);
                remaining &= remaining - 1;
                var state = states[index];
                switch (state.Kind)
                {
                    case StateKind.Literal when ToUpperAscii(character) == state.Character:
                    case StateKind.OneCharacter when character != '/':
                        next |= closures[index + 1];
                        break;
                    case StateKind.SegmentText when character != '/':
                    case StateKind.AnyText:
                        next |= closures[index];
                        break;
                    case StateKind.FolderText:
                        next |= 1UL << index;
                        if (character == '/')
                        {
                            next |= closures[state.Next];
                        }

                        break;
                }
            }

            if (next == 0)
            {
                return false;
            }

            active = next;
        }

        return (active & (1UL << _acceptState)) != 0;
    }

    /// <summary>
    /// Splits the pattern the way the replacements of <see cref="ToRegexPattern"/> do: first
    /// every <c>**/</c> from the left, then every remaining <c>**</c>, then single
    /// <c>*</c> and <c>?</c>.
    /// </summary>
    private static List<Token> Tokenize(string pattern)
    {
        var kinds = new TokenKind?[pattern.Length];
        MarkSequences(pattern, kinds, "**/", TokenKind.AnyFolders);
        MarkSequences(pattern, kinds, "**", TokenKind.AnyText);
        var tokens = new List<Token>(pattern.Length);
        for (var index = 0; index < pattern.Length; index++)
        {
            if (kinds[index] is { } kind)
            {
                tokens.Add(new Token(kind, '\0'));
                index += kind == TokenKind.AnyFolders ? 2 : 1;
                continue;
            }

            tokens.Add(pattern[index] switch
            {
                '*' => new Token(TokenKind.SegmentText, '\0'),
                '?' => new Token(TokenKind.OneCharacter, '\0'),
                var character => new Token(TokenKind.Literal, ToUpperAscii(character))
            });
        }

        return tokens;
    }

    private static void MarkSequences(string pattern, TokenKind?[] kinds, string sequence, TokenKind kind)
    {
        var index = 0;
        while (index <= pattern.Length - sequence.Length)
        {
            if (string.CompareOrdinal(pattern, index, sequence, 0, sequence.Length) == 0 &&
                IsUnmarked(kinds, index, sequence.Length))
            {
                kinds[index] = kind;
                for (var offset = 1; offset < sequence.Length; offset++)
                {
                    kinds[index + offset] = TokenKind.Covered;
                }

                index += sequence.Length;
            }
            else
            {
                index++;
            }
        }
    }

    private static bool IsUnmarked(TokenKind?[] kinds, int start, int length)
    {
        for (var index = start; index < start + length; index++)
        {
            if (kinds[index] is not null)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// One state per token, two for <c>**/</c> (an entry that may skip the group and a loop
    /// that leaves it only through a "/"), plus the accepting state.
    /// </summary>
    private static (State[]?, ulong[]?, int) BuildAutomaton(List<Token> tokens)
    {
        var states = new List<State>();
        foreach (var token in tokens)
        {
            switch (token.Kind)
            {
                case TokenKind.Literal:
                    states.Add(new State(StateKind.Literal, token.Character, 0));
                    break;
                case TokenKind.OneCharacter:
                    states.Add(new State(StateKind.OneCharacter, '\0', 0));
                    break;
                case TokenKind.SegmentText:
                    states.Add(new State(StateKind.SegmentText, '\0', 0));
                    break;
                case TokenKind.AnyText:
                    states.Add(new State(StateKind.AnyText, '\0', 0));
                    break;
                case TokenKind.AnyFolders:
                    var entry = states.Count;
                    states.Add(new State(StateKind.FolderEntry, '\0', entry + 2));
                    states.Add(new State(StateKind.FolderText, '\0', entry + 2));
                    break;
            }
        }

        var acceptState = states.Count;
        states.Add(new State(StateKind.Accept, '\0', 0));
        if (states.Count > MaxStates)
        {
            return (null, null, 0);
        }

        // Closure of a state: the states reachable without reading a character.
        var closures = new ulong[states.Count + 1];
        for (var index = states.Count - 1; index >= 0; index--)
        {
            var closure = 1UL << index;
            switch (states[index].Kind)
            {
                case StateKind.SegmentText:
                case StateKind.AnyText:
                    closure |= closures[index + 1];
                    break;
                case StateKind.FolderEntry:
                    closure |= (1UL << (index + 1)) | closures[states[index].Next];
                    break;
            }

            closures[index] = closure;
        }

        return (states.ToArray(), closures, acceptState);
    }

    private static bool IsAscii(string value) => System.Text.Ascii.IsValid(value);

    /// <summary>States of a <c>**</c> after which only the accepting state follows.</summary>
    private static ulong GetAcceptsRestMask(State[]? states, ulong[]? closures, int acceptState)
    {
        var mask = 0UL;
        if (states is null || closures is null)
        {
            return mask;
        }

        for (var index = 0; index < states.Length; index++)
        {
            if (states[index].Kind == StateKind.AnyText && (closures[index + 1] & (1UL << acceptState)) != 0)
            {
                mask |= 1UL << index;
            }
        }

        return mask;
    }

    /// <summary>
    /// Shapes between the literal prefix and suffix that need no automaton:
    /// <c>**</c> and <c>**/*</c> match anything, <c>*</c> anything without "/", and
    /// <c>**/</c> nothing or text ending with "/".
    /// </summary>
    private static MiddleKind ClassifyMiddle(TokenKind[] middle)
    {
        return middle switch
        {
            [TokenKind.AnyText] => MiddleKind.Anything,
            [TokenKind.AnyFolders, TokenKind.SegmentText] => MiddleKind.Anything,
            [TokenKind.SegmentText] => MiddleKind.WithoutSlash,
            [TokenKind.AnyFolders] => MiddleKind.EmptyOrFolders,
            _ => MiddleKind.Automaton
        };
    }

    /// <summary>The longest run of literal tokens between the prefix and the suffix ("bin/" in "**/bin/**").</summary>
    private static string LongestInnerLiteral(List<Token> tokens, int start, int end)
    {
        var longest = string.Empty;
        var runStart = -1;
        for (var index = start; index <= end; index++)
        {
            var isLiteral = index < end && tokens[index].Kind == TokenKind.Literal;
            if (isLiteral && runStart < 0)
            {
                runStart = index;
            }
            else if (!isLiteral && runStart >= 0)
            {
                if (index - runStart > longest.Length)
                {
                    longest = new string(tokens.Skip(runStart).Take(index - runStart).Select(token => token.Character).ToArray());
                }

                runStart = -1;
            }
        }

        return longest;
    }

    private static char ToUpperAscii(char character) => character is >= 'a' and <= 'z' ? (char)(character - 32) : character;

    private enum MiddleKind
    {
        Automaton,
        Anything,
        WithoutSlash,
        EmptyOrFolders
    }

    private enum TokenKind
    {
        Literal,
        OneCharacter,
        SegmentText,
        AnyText,
        AnyFolders,
        Covered
    }

    private enum StateKind
    {
        Literal,
        OneCharacter,
        SegmentText,
        AnyText,
        FolderEntry,
        FolderText,
        Accept
    }

    private readonly record struct Token(TokenKind Kind, char Character);

    private readonly record struct State(StateKind Kind, char Character, int Next);
}
