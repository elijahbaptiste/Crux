namespace CruxDesk;

public class Chat {
  public string Id { get; set; } = Guid.NewGuid().ToString("N")[..12];

  public string Title { get; set; } = "New chat";

  public List<Msg> Messages { get; set; } = new();

  public string Summary { get; set; }
  public int Summarized { get; set; }

  public override string ToString() => Title;
}
