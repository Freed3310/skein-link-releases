using SkeinLink.Core.Personal;
using Xunit;

namespace SkeinLink.Core.Tests;

public class CallRouteTests
{
    [Fact]
    public void WaitForOneCallAndPreserveUserChoiceUntilHangup()
    {
        var route = new CallRouteSelection();
        route.SetActive(true);
        Assert.Null(route.TakeRequest(0));
        Assert.Null(route.TakeRequest(2));
        Assert.Equal(CallRoute.Computer, route.TakeRequest(1));
        route.Select(CallRoute.Phone);
        Assert.Equal(CallRoute.Phone, route.TakeRequest(1));
        for (int i = 0; i < 14400; i++)
        {
            route.SetActive(true);
            Assert.Null(route.TakeRequest(1));
        }
        route.Select(CallRoute.Computer);
        Assert.Equal(CallRoute.Computer, route.TakeRequest(1));
        route.Select(CallRoute.Phone);
        route.SetActive(false);
        Assert.Null(route.TakeRequest(1));
        route.SetActive(true);
        Assert.Equal(CallRoute.Computer, route.TakeRequest(1));
    }

    [Fact]
    public void ManualChoiceWinsBeforePhoneLineAppears()
    {
        var route = new CallRouteSelection();
        route.SetActive(true);
        route.Select(CallRoute.Phone);
        Assert.Null(route.TakeRequest(0));
        Assert.Equal(CallRoute.Phone, route.TakeRequest(1));
    }
}
