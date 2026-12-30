namespace FlowERP;

using System;

public static class AppUrls
{

    public static string Path(string url) =>
        string.IsNullOrEmpty(url) ? string.Empty
        : Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.PathAndQuery : url;
}
