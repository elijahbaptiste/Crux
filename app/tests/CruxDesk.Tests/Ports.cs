using System.Net;
using System.Net.Sockets;

namespace CruxDesk.Tests;

public static class Ports {
  public static int Free() {
    var l = new TcpListener(IPAddress.Loopback, 0);
    l.Start();
    int port = ((IPEndPoint)l.LocalEndpoint).Port;
    l.Stop();
    return port;
  }
}
