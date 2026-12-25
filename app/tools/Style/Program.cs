using Style;

if (args.Length != 2 || args[0] is not ("check" or "fix")) {
  Console.Error.WriteLine("usage: Style check|fix <folder>");
  return 2;
}

bool fix = args[0] == "fix";
int failures = 0;
foreach (string path in SourceFiles.Under(args[1])) {
  string before = File.ReadAllText(path).ReplaceLineEndings("\n");
  string after = before;
  if (path.EndsWith(".cs")) {
    after = await CSharpStyle.Format(before);
    if (fix && after != before) {
      File.WriteAllText(path, after);
    }
  }

  List<string> problems = Rules.Problems(path, fix ? after : before).ToList();
  if (!fix && after != before) {
    problems.Add("is not formatted; run: dotnet run --project tools/Style -- fix .");
  }

  foreach (string problem in problems) {
    Console.WriteLine($"{path}: {problem}");
  }

  failures += problems.Count;
}

Console.WriteLine($"{failures} style problems");
return failures == 0 ? 0 : 1;
