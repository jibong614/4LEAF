namespace FourLeafServer;

// 관리 프로그램(Manager/)도 이 파일을 링크해서 "확인해 보기"에 쓴다.

/// <summary>
/// 금칙어. 목록의 말이 들어 있는 글을 찾는다. 대소문자와 전각·반각은 구분하지 않는다.
/// 글자 사이에 넣은 기호는 무시한다("바.보"). 띄어 쓴 것은 앞뒤가 다른 글자에 붙어 있지 않을 때만 같은 말로 본다:
/// "바 보"는 찾지만 "나는 바 보러 간다"는 찾지 않는다.
/// </summary>
internal sealed class WordFilter
{
    private readonly ModerationMatcher _written, _spread;

    /// <summary>설정에 적힌 그대로의 목록.</summary>
    public string[] Terms { get; }

    public WordFilter(string[] terms)
    {
        Terms = terms;
        string[] folded = Array.ConvertAll(terms, Fold);
        _written = new ModerationMatcher(folded);
        // 기호가 든 말은 적은 그대로만 찾는다. "a.b" 에서 기호를 빼면 뜻밖의 글까지 막는다
        _spread = new ModerationMatcher(folded.Where(t => t.All(c => char.IsLetterOrDigit(c) || char.IsWhiteSpace(c)))
            .Select(t => string.Concat(t.Where(char.IsLetterOrDigit))).ToArray());
    }

    /// <summary>글에 들어 있는 금칙어와 글에서의 자리. 없으면 null.</summary>
    public (string Term, int Offset)? Find(string text)
    {
        if (Terms.Length == 0 || text.Length == 0) return null;
        string folded = Fold(text);
        if (_written.Find(folded) is { } found) return found;

        // 글자와 숫자만 이어 붙인다. gaps[i] = i 번째 글자 앞에 있던 것(없음, 기호, 공백). 끝에 하나를 더 둔다
        var letters = new List<char>(folded.Length);
        var at = new List<int>(folded.Length);
        var gaps = new List<Gap>(folded.Length + 1);
        var gap = Gap.Symbol; // 글의 처음은 끊긴 자리다
        for (int i = 0; i < folded.Length; i++)
        {
            char c = folded[i];
            if (char.IsLetterOrDigit(c))
            {
                letters.Add(c);
                at.Add(i);
                gaps.Add(gap);
                gap = Gap.None;
            }
            else if (char.IsWhiteSpace(c)) gap = Gap.Space;
            else if (gap == Gap.None) gap = Gap.Symbol;
        }
        gaps.Add(Gap.Symbol); // 글의 끝도 끊긴 자리다

        bool Accept(int start, int end)
        {
            for (int i = start + 1; i <= end; i++)
                if (gaps[i] == Gap.Space) return gaps[start] != Gap.None && gaps[end + 1] != Gap.None;
            return true;
        }
        return _spread.Find(letters.ToArray(), Accept) is { } spread ? (spread.Term, at[spread.Offset]) : null;
    }

    private enum Gap : byte { None, Symbol, Space }

    private static string Fold(string text)
        => string.Create(text.Length, text, (to, from) =>
        {
            for (int i = 0; i < to.Length; i++)
                to[i] = from[i] is >= '\uFF01' and <= '\uFF5E' ? (char)(from[i] - 0xFEE0) : from[i] == '\u3000' ? ' ' : from[i];
        });
}

/// <summary>설정이 바뀔 때 단어 목록의 공통 접두사를 한 번 구성한다. 채팅은 일치하는 경로만 탐색한다.</summary>
internal sealed class ModerationMatcher
{
    private sealed class Node
    {
        public Dictionary<char, Node>? Children { get; set; }
        public int? TermIndex { get; set; }
    }

    private readonly Node _root = new();
    public string[] Terms { get; }

    public ModerationMatcher(string[] terms)
    {
        Terms = terms;
        for (int i = 0; i < terms.Length; i++)
        {
            var node = _root;
            foreach (char c in terms[i])
            {
                var children = node.Children ??= new();
                char key = char.ToUpperInvariant(c);
                if (!children.TryGetValue(key, out var next))
                    children.Add(key, next = new());
                node = next;
            }
            node.TermIndex ??= i;
        }
    }

    /// <summary>목록에서 가장 앞에 있는 말. accept 를 주면 찾은 자리(처음, 끝 글자)를 받아들일지 묻는다.</summary>
    public (string Term, int Offset)? Find(ReadOnlySpan<char> text, Func<int, int, bool>? accept = null)
    {
        int bestIndex = Terms.Length;
        int offset = 0;
        for (int start = 0; start < text.Length && bestIndex != 0; start++)
        {
            var node = _root;
            for (int i = start; i < text.Length; i++)
            {
                if (node.Children is null || !node.Children.TryGetValue(char.ToUpperInvariant(text[i]), out var next))
                    break;
                node = next;
                if (node.TermIndex is int index && index < bestIndex && (accept is null || accept(start, i)))
                {
                    bestIndex = index;
                    offset = start;
                }
            }
        }
        return bestIndex < Terms.Length ? (Terms[bestIndex], offset) : null;
    }
}
