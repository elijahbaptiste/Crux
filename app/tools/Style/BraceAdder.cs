using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Style;

internal sealed class BraceAdder : CSharpSyntaxRewriter {
  public override SyntaxNode VisitIfStatement(IfStatementSyntax node) {
    IfStatementSyntax visited = (IfStatementSyntax)base.VisitIfStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitElseClause(ElseClauseSyntax node) {
    ElseClauseSyntax visited = (ElseClauseSyntax)base.VisitElseClause(node);
    return visited.Statement is IfStatementSyntax
      ? visited
      : visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitForStatement(ForStatementSyntax node) {
    ForStatementSyntax visited = (ForStatementSyntax)base.VisitForStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitForEachStatement(ForEachStatementSyntax node) {
    ForEachStatementSyntax visited = (ForEachStatementSyntax)base.VisitForEachStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitForEachVariableStatement(ForEachVariableStatementSyntax node) {
    ForEachVariableStatementSyntax visited = (ForEachVariableStatementSyntax)
      base.VisitForEachVariableStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitWhileStatement(WhileStatementSyntax node) {
    WhileStatementSyntax visited = (WhileStatementSyntax)base.VisitWhileStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitDoStatement(DoStatementSyntax node) {
    DoStatementSyntax visited = (DoStatementSyntax)base.VisitDoStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitUsingStatement(UsingStatementSyntax node) {
    UsingStatementSyntax visited = (UsingStatementSyntax)base.VisitUsingStatement(node);
    return visited.Statement is UsingStatementSyntax
      ? visited
      : visited.WithStatement(Braced(visited.Statement));
  }

  public override SyntaxNode VisitLockStatement(LockStatementSyntax node) {
    LockStatementSyntax visited = (LockStatementSyntax)base.VisitLockStatement(node);
    return visited.WithStatement(Braced(visited.Statement));
  }

  private static StatementSyntax Braced(StatementSyntax statement) {
    return statement is BlockSyntax ? statement : SyntaxFactory.Block(statement);
  }
}
