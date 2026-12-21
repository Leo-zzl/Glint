using System.Net;

namespace Glint.Inference;

/// <summary>The Windows system proxy (WinINET settings: manual, PAC script or auto-detect).</summary>
public static class SystemProxy
{
    /// <summary>Read fresh each time so a proxy change applies on the next "保存并应用".</summary>
    public static IWebProxy Create()
    {
        var proxy = WebRequest.GetSystemWebProxy();
        proxy.Credentials = CredentialCache.DefaultCredentials;
        return proxy;
    }

    /// <summary>Human-readable route for a URL, e.g. "系统代理 proxy.corp:8080" or "直连".</summary>
    public static string Describe(Uri target)
    {
        if (target.IsLoopback)
        {
            return "本机直连";
        }
        try
        {
            var proxy = Create();
            if (proxy.IsBypassed(target))
            {
                return "直连（系统代理未设置或已绕过）";
            }
            var route = proxy.GetProxy(target);
            return route is null || route == target ? "直连（系统代理未设置或已绕过）" : $"系统代理 {route.Authority}";
        }
        catch (Exception)
        {
            return "系统代理（无法读取详情）";
        }
    }
}
