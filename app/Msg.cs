namespace CruxDesk;

public class Msg {
  public string Role { get; set; }

  public string Content { get; set; } = "";

  public string Thinking { get; set; }

  public string Note { get; set; }

  public List<Attachment> Files { get; set; }
}
