namespace SkeinLink.Core.Personal;

public enum CallRoute { Unavailable, Connecting, Computer, Phone, Busy, Denied }

public sealed class CallRouteSelection
{
    public bool Active { get; private set; }
    public CallRoute? Pending { get; private set; }

    public void SetActive(bool active)
    {
        if (Active == active) return;
        Active = active;
        Pending = active ? CallRoute.Computer : null;
    }

    public void Select(CallRoute route)
    {
        if (Active && route is CallRoute.Phone or CallRoute.Computer) Pending = route;
    }

    public CallRoute? TakeRequest(int activeCalls)
    {
        if (activeCalls != 1) return null;
        var request = Pending;
        Pending = null;
        return request;
    }
}
