using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Controls;

namespace CruxDesk;

internal sealed class Turn {
  public Chat Chat;
  public Msg User;
  public Msg Old;
  public Msg Reply = new() { Role = "assistant" };
  public Dictionary<string, string> Values;
  public Tools Tools;
  public TextBox Live;
  public TextBlock Status;
  public CancellationToken Cancel;
  public JsonArray Messages = new();
  public StringBuilder Content = new();
  public StringBuilder Thinking = new();
  public DateTime Drawn = DateTime.MinValue;
  public int Images;
  public bool Think;
  public bool Accepted;
  public bool Regenerate;
  public bool Queued;
}
