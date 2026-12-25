# Contributing

Bug reports, hardware reports and code changes are welcome.

## Report a problem

Open a [new issue](../../issues/new/choose) and pick a form. Report security problems privately, as [SECURITY.md](SECURITY.md) explains.

## License of contributions

The project uses the [MIT + No Capture License (MITNC-1.1)](LICENSE). It is source-available, not open source. Read it before you contribute, because it does not give rights to Excluded Parties as it defines them.

By sending a contribution you agree that it is licensed under that same license, and that you have the right to license it that way. Do not paste in code from elsewhere unless its license allows this, and keep its copyright notices. A new third-party component also needs an entry in [the notices](app/THIRD-PARTY-NOTICES.txt).

## Change the app

1. For a large change, open an issue first.
2. Follow the [Google C# style guide](https://google.github.io/styleguide/csharp-style.html): 2-space indents, 100 columns, functions of at most 80 lines, braces everywhere and `_camelCase` for non-public fields and properties. Code, scripts and project files carry no comments.
3. From the `app` folder, run the style check and the tests:

   ```powershell
   dotnet run --project tools\Style -- check .
   dotnet test tests\CruxDesk.Tests -c Release --filter Category=Regression
   ```

4. Open a pull request. Say what changed, why, and what you tested. Say plainly if you did not try it with a real model.

[The technical notes](app/DEVELOPING.md) explain how to build and which other tests exist. They run on GitHub for pull requests that change `app/`.

## The engine

CruxVK's source code is not published yet, so engine changes cannot be taken here for now. Hardware and speed reports help. [The engine page](engine/README.md) lists what to include.
