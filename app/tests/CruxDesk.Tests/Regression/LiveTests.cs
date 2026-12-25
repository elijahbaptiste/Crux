using System.Net;

namespace CruxDesk.Tests;

[Trait("Category", "Regression")]
public class LiveTests {
  [Theory]
  [InlineData(HttpStatusCode.GatewayTimeout, 4)]
  [InlineData(HttpStatusCode.TooManyRequests, 4)]
  [InlineData(HttpStatusCode.NotFound, 1)]
  [InlineData(HttpStatusCode.UnprocessableEntity, 1)]
  public async Task Only_an_outage_is_tried_again_and_it_still_fails_if_it_lasts(
    HttpStatusCode status,
    int expected
  ) {
    int calls = 0;
    await Assert.ThrowsAsync<HttpRequestException>(() =>
      Live.Call<int>(
        () => {
          calls++;
          throw new HttpRequestException("no", null, status);
        },
        0
      )
    );
    Assert.Equal(expected, calls);
  }

  [Fact]
  public async Task A_changed_answer_is_not_tried_again() {
    int calls = 0;
    await Assert.ThrowsAsync<InvalidOperationException>(() =>
      Live.Call<int>(
        () => {
          calls++;
          throw new InvalidOperationException();
        },
        0
      )
    );
    Assert.Equal(1, calls);
  }
}
