using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Style;

internal sealed class LongStringSplitter : CSharpSyntaxRewriter {
  private const int _longestPiece = 70;

  public override SyntaxNode VisitLiteralExpression(LiteralExpressionSyntax node) {
    string text = node.Token.Text;
    bool isPlain =
      node.IsKind(SyntaxKind.StringLiteralExpression)
      && text.StartsWith('"')
      && !text.StartsWith("\"\"\"")
      && text.EndsWith('"');
    if (!isPlain || text.Length <= _longestPiece || CannotBeSplit(node)) {
      return node;
    }

    List<string> pieces = Words(text[1..^1]).Select(piece => $"\"{piece}\"").ToList();
    return Joined(node, pieces);
  }

  public override SyntaxNode VisitInterpolatedStringExpression(
    InterpolatedStringExpressionSyntax node
  ) {
    string start = node.StringStartToken.Text;
    if (start != "$\"" || node.ToString().Length <= _longestPiece || CannotBeSplit(node)) {
      return base.VisitInterpolatedStringExpression(node);
    }

    List<string> pieces = [];
    string current = "";
    foreach (InterpolatedStringContentSyntax content in node.Contents) {
      bool isText = content is InterpolatedStringTextSyntax;
      foreach (string part in isText ? Words(content.ToString()) : [content.ToString()]) {
        if (current.Length > 0 && current.Length + part.Length > _longestPiece) {
          pieces.Add($"$\"{current}\"");
          current = "";
        }

        current += part;
      }
    }

    pieces.Add($"$\"{current}\"");
    return pieces.Count == 1 ? node : Joined(node, pieces);
  }

  private static bool CannotBeSplit(ExpressionSyntax node) {
    return node.Ancestors()
      .Any(ancestor =>
        ancestor
          is InterpolationSyntax
            or AttributeSyntax
            or PatternSyntax
            or CaseSwitchLabelSyntax
      );
  }

  private static IEnumerable<string> Words(string escaped) {
    string current = "";
    foreach (
      string word in System
        .Text.RegularExpressions.Regex.Split(escaped, "(?<= )")
        .Where(word => word.Length > 0)
    ) {
      if (current.Length > 0 && current.Length + word.Length > _longestPiece) {
        yield return current;
        current = "";
      }

      current += word;
    }

    yield return current;
  }

  private static ExpressionSyntax Joined(ExpressionSyntax node, List<string> pieces) {
    if (pieces.Count == 1) {
      return node;
    }

    string joined = string.Join(" + ", pieces);
    bool needsParentheses =
      node.Parent
      is MemberAccessExpressionSyntax
        or ElementAccessExpressionSyntax
        or ConditionalAccessExpressionSyntax;
    return SyntaxFactory
      .ParseExpression(needsParentheses ? $"({joined})" : joined)
      .WithTriviaFrom(node);
  }
}
