using System.Net;

namespace CruxDesk.Tests;

public static class Live {
  const int _tries = 4;

  public static bool IsOutage(Exception e) =>
    e switch {
      TaskCanceledException => true,
      HttpRequestException web => web.StatusCode
        is null
          or HttpStatusCode.RequestTimeout
          or HttpStatusCode.Forbidden
          or HttpStatusCode.TooManyRequests
          or >= HttpStatusCode.InternalServerError,
      _ => false,
    };

  public static async Task<T> Call<T>(Func<Task<T>> call, int pauseSeconds = 15) {
    for (int attempt = 1; ; attempt++) {
      try {
        return await call();
      } catch (Exception e) when (attempt < _tries && IsOutage(e)) {
        await Task.Delay(TimeSpan.FromSeconds(pauseSeconds * attempt));
      }
    }
  }
}
