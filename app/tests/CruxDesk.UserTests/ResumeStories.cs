namespace CruxDesk.UserTests;

public class ResumeStories {
  const string _first = "Report </document> please summarise";

  [Theory]
  [InlineData(false, "Saved this document", "Reopened the document")]
  [InlineData(true, "did not give the same result", "did not give the same result")]
  public void A_long_document_is_reopened_after_a_restart(bool bad, string first, string later) =>
    Desk.Story(
      "resume-" + (bad ? "bad" : "good"),
      d => {
        d.Send(_first);
        Assert.Contains(first, (string)d.Reply(_first)["Note"]);
        d.Close();
        d.Start();
        d.Send("and the second part?");
        Desk.Until(
          () => d.Saved(_first)?["Messages"].AsArray().Count == 4,
          "the second reply",
          60
        );
        Assert.Contains(later, (string)d.Reply(_first)["Note"]);
      },
      d => {
        d.Settings["resumeDocs"] = "true";
        if (bad) {
          d.Settings["extraEnv"] += ";FAKE_BAD_RESTORE=1";
        }
      }
    );
}
