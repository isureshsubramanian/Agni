namespace Agni.Web;

public enum SecurityEventKind
{
    RefusedAccess,
    FailedLogin,
    CrossSiteRefusal,
    LimitReached,
    BrokenRequest,
    KeyOrPasswordChanged,
    SessionsEnded,
}
