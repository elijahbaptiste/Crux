using CSharpier.Core;
using CSharpier.Core.CSharp;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Style;

internal static class CSharpStyle {
  private const int _formatterWidth = 98;
  private const int _indentSize = 2;

  public static async Task<string> Format(string source) {
    SyntaxNode root = CSharpSyntaxTree.ParseText(source).GetRoot();
    root = new CommentRemover().Visit(root);
    root = new BraceAdder().Visit(root);
    root = new LongStringSplitter().Visit(root);

    CodeFormatterOptions options = new() { Width = _formatterWidth, IndentSize = _indentSize };
    CodeFormatterResult result = await CSharpFormatter.FormatAsync(root.ToFullString(), options);
    if (result.ErrorDiagnostics.Any()) {
      throw new InvalidOperationException(string.Join("\n", result.ErrorDiagnostics));
    }

    return BraceJoiner.Join(result.Code.ReplaceLineEndings("\n"));
  }
}
