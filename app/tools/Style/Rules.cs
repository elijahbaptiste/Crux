using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Style;

internal static class Rules {
  private const int _columnLimit = 100;
  private const int _functionLineLimit = 80;

  public static IEnumerable<string> Problems(string path, string text) {
    string[] lines = text.ReplaceLineEndings("\n").Split('\n');
    for (int i = 0; i < lines.Length; i++) {
      if (lines[i].Contains('\t')) {
        yield return $"line {i + 1} has a tab";
      }
    }

    IEnumerable<string> problems = Path.GetExtension(path) switch {
      ".cs" => CSharpProblems(text),
      ".xaml" or ".csproj" => Comments(lines, "<!--"),
      ".ps1" => Comments(lines, @"^\s*#|<#"),
      _ => Comments(lines, @"^\s*#|\s#\s"),
    };
    foreach (string problem in problems) {
      yield return problem;
    }
  }

  private static IEnumerable<string> Comments(string[] lines, string pattern) {
    for (int i = 0; i < lines.Length; i++) {
      if (Regex.IsMatch(lines[i], pattern)) {
        yield return $"line {i + 1} has a comment";
      }
    }
  }

  private static IEnumerable<string> CSharpProblems(string text) {
    SyntaxTree tree = CSharpSyntaxTree.ParseText(text);
    SyntaxNode root = tree.GetRoot();
    foreach (SyntaxTrivia trivia in root.DescendantTrivia().Where(CommentRemover.IsComment)) {
      yield return $"line {Line(tree, trivia.Span.Start)} has a comment";
    }

    foreach (string problem in LongLines(tree, root, text)) {
      yield return problem;
    }

    foreach (string problem in LongFunctions(tree, root)) {
      yield return problem;
    }

    foreach (string problem in FieldNames(tree, root)) {
      yield return problem;
    }
  }

  private static IEnumerable<string> LongLines(SyntaxTree tree, SyntaxNode root, string text) {
    HashSet<int> exempt = [];
    foreach (SyntaxToken token in root.DescendantTokens()) {
      bool unbreakable =
        token.Text.StartsWith('@')
        || token.Text.StartsWith("\"\"\"")
        || token.IsKind(SyntaxKind.MultiLineRawStringLiteralToken)
        || token.IsKind(SyntaxKind.InterpolatedMultiLineRawStringStartToken)
        || (token.IsKind(SyntaxKind.StringLiteralToken) && !token.Text.Contains(' '));
      if (unbreakable || token.Parent is InterpolatedStringTextSyntax) {
        FileLinePositionSpan span = tree.GetLineSpan(token.Span);
        for (int i = span.StartLinePosition.Line; i <= span.EndLinePosition.Line; i++) {
          exempt.Add(i);
        }
      }
    }

    string[] lines = text.Split('\n');
    for (int i = 0; i < lines.Length; i++) {
      if (lines[i].Length > _columnLimit && !exempt.Contains(i)) {
        yield return $"line {i + 1} is longer than {_columnLimit} columns";
      }
    }
  }

  private static IEnumerable<string> LongFunctions(SyntaxTree tree, SyntaxNode root) {
    foreach (SyntaxNode node in root.DescendantNodes()) {
      if (node is not (BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax)) {
        continue;
      }

      FileLinePositionSpan span = tree.GetLineSpan(node.Span);
      int lines = span.EndLinePosition.Line - span.StartLinePosition.Line + 1;
      if (lines > _functionLineLimit) {
        yield return $"line {span.StartLinePosition.Line + 1}: function has {lines} lines, "
          + $"more than {_functionLineLimit}";
      }
    }
  }

  private static IEnumerable<string> FieldNames(SyntaxTree tree, SyntaxNode root) {
    foreach (
      FieldDeclarationSyntax field in root.DescendantNodes().OfType<FieldDeclarationSyntax>()
    ) {
      bool isPublic = field.Modifiers.Any(SyntaxKind.PublicKeyword);
      foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables) {
        string name = variable.Identifier.Text;
        bool isPascal = char.IsUpper(name[0]);
        bool isUnderscored = name.StartsWith('_') && name.Length > 1 && char.IsLower(name[1]);
        if (isPublic ? !isPascal : !isUnderscored) {
          string wanted = isPublic ? "PascalCase" : "_camelCase";
          yield return $"line {Line(tree, variable.SpanStart)}: {name} should be {wanted}";
        }
      }
    }
  }

  private static int Line(SyntaxTree tree, int position) {
    return tree.GetLineSpan(
        new Microsoft.CodeAnalysis.Text.TextSpan(position, 0)
      ).StartLinePosition.Line + 1;
  }
}
