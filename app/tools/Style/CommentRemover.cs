using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Style;

internal sealed class CommentRemover : CSharpSyntaxRewriter {
  public override SyntaxToken VisitToken(SyntaxToken token) {
    SyntaxToken visited = base.VisitToken(token);
    return visited
      .WithLeadingTrivia(Strip(visited.LeadingTrivia))
      .WithTrailingTrivia(Strip(visited.TrailingTrivia));
  }

  public static bool IsComment(SyntaxTrivia trivia) {
    return trivia.Kind()
      is SyntaxKind.SingleLineCommentTrivia
        or SyntaxKind.MultiLineCommentTrivia
        or SyntaxKind.SingleLineDocumentationCommentTrivia
        or SyntaxKind.MultiLineDocumentationCommentTrivia;
  }

  private static SyntaxTriviaList Strip(SyntaxTriviaList trivia) {
    if (!trivia.Any(IsComment)) {
      return trivia;
    }

    List<SyntaxTrivia> kept = [];
    for (int i = 0; i < trivia.Count; i++) {
      if (!IsComment(trivia[i])) {
        kept.Add(trivia[i]);
        continue;
      }

      bool ownLine =
        kept.Count == 0
        || kept[^1].IsKind(SyntaxKind.EndOfLineTrivia)
        || kept[^1].IsKind(SyntaxKind.WhitespaceTrivia);
      bool endsLine = i + 1 < trivia.Count && trivia[i + 1].IsKind(SyntaxKind.EndOfLineTrivia);
      if (ownLine && endsLine) {
        if (kept.Count > 0 && kept[^1].IsKind(SyntaxKind.WhitespaceTrivia)) {
          kept.RemoveAt(kept.Count - 1);
        }

        i++;
      }
    }

    return SyntaxFactory.TriviaList(kept);
  }
}
