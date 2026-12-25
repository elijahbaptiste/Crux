using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Style;

internal static class BraceJoiner {
  public static string Join(string source) {
    SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();
    List<TextChange> changes = [];
    foreach (SyntaxToken token in root.DescendantTokens()) {
      SyntaxToken previous = token.GetPreviousToken();
      if (previous.RawKind == 0 || !MovesUp(token, previous)) {
        continue;
      }

      TextSpan gap = TextSpan.FromBounds(previous.Span.End, token.SpanStart);
      string between = source.Substring(gap.Start, gap.Length);
      if (between.Contains('\n') && !between.Contains('#')) {
        changes.Add(new TextChange(gap, " "));
      }
    }

    return SourceText.From(source).WithChanges(changes).ToString();
  }

  private static bool MovesUp(SyntaxToken token, SyntaxToken previous) {
    if (token.IsKind(SyntaxKind.OpenBraceToken)) {
      return token.Parent is not (InterpolationSyntax or BlockSyntax { Parent: BlockSyntax })
        && !previous.IsKind(SyntaxKind.OpenBraceToken)
        && !previous.IsKind(SyntaxKind.SemicolonToken)
        && !previous.IsKind(SyntaxKind.CommaToken);
    }

    bool continuesStatement =
      token.Kind()
      is SyntaxKind.ElseKeyword
        or SyntaxKind.CatchKeyword
        or SyntaxKind.FinallyKeyword;
    bool closesDo = token.IsKind(SyntaxKind.WhileKeyword) && token.Parent is DoStatementSyntax;
    return previous.IsKind(SyntaxKind.CloseBraceToken) && (continuesStatement || closesDo);
  }
}
