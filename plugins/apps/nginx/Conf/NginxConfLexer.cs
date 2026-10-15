namespace ThisDLL.Plugin.Nginx
{
    internal enum ConfTokenKind
    {
        Word,
        LBrace,
        RBrace,
        Semicolon,
        End
    }

    /// <summary>配置词法单元（带行列号，便于报错定位）</summary>
    internal sealed class ConfToken
    {
        public ConfTokenKind Kind;
        public string Text;
        public int Line;
        public int Column;

        public override string ToString() => $"{Kind}:{Text}";
    }

    /// <summary>
    /// nginx 风格配置的分词器：识别单词、引号字符串、{ } ; 与 # 行注释。
    /// 语法错误（如引号未闭合）交由解析器以诊断形式回报，不在此处抛异常。
    /// </summary>
    internal static class NginxConfLexer
    {
        public static List<ConfToken> Tokenize(string text, List<Diagnostic> errors)
        {
            var tokens = new List<ConfToken>();
            if (string.IsNullOrEmpty(text)) return tokens;

            var line = 1;
            var col = 1;
            var i = 0;

            while (i < text.Length)
            {
                var c = text[i];

                // 换行/回车
                if (c == '\n') { line++; col = 1; i++; continue; }
                if (c == '\r') { i++; continue; }

                // 行注释：跳到行尾
                if (c == '#')
                {
                    while (i < text.Length && text[i] != '\n') { i++; col++; }
                    continue;
                }

                if (char.IsWhiteSpace(c)) { i++; col++; continue; }

                if (c == '{') { tokens.Add(new ConfToken { Kind = ConfTokenKind.LBrace, Text = "{", Line = line, Column = col }); i++; col++; continue; }
                if (c == '}') { tokens.Add(new ConfToken { Kind = ConfTokenKind.RBrace, Text = "}", Line = line, Column = col }); i++; col++; continue; }
                if (c == ';') { tokens.Add(new ConfToken { Kind = ConfTokenKind.Semicolon, Text = ";", Line = line, Column = col }); i++; col++; continue; }

                if (c == '"' || c == '\'')
                {
                    var quote = c;
                    var startLine = line;
                    var startCol = col;
                    i++; col++;
                    var sb = new System.Text.StringBuilder();
                    var closed = false;
                    while (i < text.Length)
                    {
                        var ch = text[i];
                        if (ch == '\\' && i + 1 < text.Length)
                        {
                            sb.Append(text[i + 1]);
                            i += 2;
                            col += 2;
                            continue;
                        }
                        if (ch == quote)
                        {
                            closed = true;
                            i++;
                            col++;
                            break;
                        }
                        if (ch == '\n') { line++; col = 1; }
                        else { col++; }
                        sb.Append(ch);
                        i++;
                    }

                    if (!closed)
                    {
                        errors?.Add(Diagnostic.Error(startLine, startCol, $"引号未闭合（{quote}）"));
                        break;
                    }

                    tokens.Add(new ConfToken { Kind = ConfTokenKind.Word, Text = sb.ToString(), Line = startLine, Column = startCol });
                    continue;
                }

                // 普通单词：直到空白或分隔符
                {
                    var startCol = col;
                    var startLine = line;
                    var sb = new System.Text.StringBuilder();
                    while (i < text.Length)
                    {
                        var ch = text[i];
                        if (ch == '\n' || ch == '\r' || char.IsWhiteSpace(ch)) break;
                        if (ch == '{' || ch == '}' || ch == ';' || ch == '#') break;
                        sb.Append(ch);
                        i++;
                        col++;
                    }
                    if (sb.Length > 0)
                    {
                        tokens.Add(new ConfToken { Kind = ConfTokenKind.Word, Text = sb.ToString(), Line = startLine, Column = startCol });
                    }
                    else
                    {
                        // 无法识别的字符（如孤立的引号已在上方处理），跳过以免死循环
                        i++;
                        col++;
                    }
                }
            }

            tokens.Add(new ConfToken { Kind = ConfTokenKind.End, Text = "", Line = line, Column = col });
            return tokens;
        }
    }
}
