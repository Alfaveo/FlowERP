namespace FlowERP;

using System;
using System.Globalization;
using System.Linq;
using System.Net;
using Jetveo.Runtime.Api.Email;

public static class AppEmails
{
    private const string HelpUrl = "https://flowerp.com/docs";
    private const string Primary = "#4b1932";
    private const string PrimaryDark = "#331022";
    private const string PrimaryLightest = "#faf2f5";
    private const string Accent = "#b83a52";
    private const string AccentSoft = "#fdf0f2";
    private const string Text = "#2c1518";
    private const string SecondaryText = "#6b5a5d";
    private const string Border = "#e8e0d8";
    private const string Background = "#fcf7f9";
    private const string Font = "'Segoe UI',Roboto,Helvetica,Arial,sans-serif";

    public static EmailContent UserCreated(UserCreatedEmailModel model)
    {
        var url = model.ApplicationUrl ?? "";
        var instructions = model.SignInMethod switch
        {
            UserSignInMethod.Google => "Use your Google account to sign in.",
            UserSignInMethod.Microsoft => "Use your Microsoft account to sign in.",
            _ => "Follow the separate password setup link before signing in."
        };
        return Message("Welcome to FlowERP", $"Your login is {model.Login}. {instructions}", "Open FlowERP", url, url);
    }

    public static EmailContent PasswordReset(PasswordResetEmailModel model)
    {
        var note = $"Set a new password for {model.Login}. This single-use link expires at {model.ExpiresAt.UtcDateTime:u}. If you did not request this, ignore this email.";
        return Message("Set your FlowERP password", note, "Set password", model.ResetUrl, model.ApplicationUrl);
    }

    public static EmailContent AccessRequested(AccessRequestedEmailModel model)
    {
        var note = $"{model.RequesterName} ({model.RequesterEmail}) requested access through {model.ServiceLabel}. Review the request before assigning a role.";
        return Message("FlowERP access request", note, "Review request", model.ReviewUrl, model.ApplicationUrl);
    }

    private static EmailContent Message(string title, string note, string action, string url, string appUrl)
    {
        var content = Heading(title) + Paragraph(Encode(note)) + Button(action, url);
        var html = Layout(title, appUrl ?? "", content);
        return new(title, html, $"{title}\n\n{note}\n\n{action}: {url}");
    }

    private static string DisplayUrl(string url)
    {
        var trimmed = (url ?? "").Trim().TrimEnd('/');
        var schemeEnd = trimmed.IndexOf("://", StringComparison.Ordinal);
        return schemeEnd >= 0 ? trimmed[(schemeEnd + 3)..] : trimmed;
    }

    private static string LogoUrl(string appUrl)
    {
        try
        {
            var logo = App.Urls.Resources.logo_png.Generate();
            if (string.IsNullOrEmpty(logo)) return "";
            if (logo.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || logo.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return logo;
            return (appUrl ?? "").TrimEnd('/') + "/" + logo.TrimStart('/');
        }
        catch { return ""; }
    }

    private static string TextFooter(string appUrl) =>
        $"""
        Need help? See the documentation: {HelpUrl}
        FlowERP: {appUrl}

        This is an automated message. Please do not reply.
        """;

    private static string Encode(string value) => WebUtility.HtmlEncode(value ?? "");

    private static string Link(string url, string encodedLabel) =>
        $"""<a href="{Encode(url)}" target="_blank" style="color:{Accent};text-decoration:underline;font-weight:600">{encodedLabel}</a>""";

    private static string Heading(string text) =>
        $"""<h1 style="margin:0 0 20px;font-family:{Font};font-size:24px;line-height:32px;mso-line-height-rule:exactly;font-weight:700;color:{Text}">{Encode(text)}</h1>""";

    private static string SubHeading(string text) =>
        $"""<h2 style="margin:0 0 12px;font-family:{Font};font-size:17px;line-height:24px;mso-line-height-rule:exactly;font-weight:700;color:{Text}">{Encode(text)}</h2>""";

    private static string Paragraph(string html, bool small = false) =>
        small
            ? $"""<p style="margin:0 0 12px;font-family:{Font};font-size:13px;line-height:20px;mso-line-height-rule:exactly;color:{SecondaryText}">{html}</p>"""
            : $"""<p style="margin:0 0 16px;font-family:{Font};font-size:15px;line-height:24px;mso-line-height-rule:exactly;color:{Text}">{html}</p>""";

    private static string Divider() =>
        $"""<table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:24px 0"><tr><td height="1" bgcolor="{Border}" style="height:1px;line-height:1px;font-size:1px;background-color:{Border}">&nbsp;</td></tr></table>""";

    private static string Notice(string html) =>
        $"""
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:0 0 4px"><tr>
        <td bgcolor="{AccentSoft}" style="background-color:{AccentSoft};border-left:4px solid {Accent};border-radius:8px;padding:12px 16px;font-family:{Font};font-size:14px;line-height:21px;mso-line-height-rule:exactly;color:{SecondaryText}">{html}</td>
        </tr></table>
        """;

    private static string Details(params (string Label, string ValueHtml)[] rows)
    {
        var cells = string.Concat(rows.Select(r =>
            $"""
            <tr>
            <td width="140" valign="top" class="em-label" style="width:140px;padding:6px 12px 6px 0;font-family:{Font};font-size:14px;line-height:20px;mso-line-height-rule:exactly;color:{SecondaryText}">{Encode(r.Label)}</td>
            <td valign="top" style="padding:6px 0;font-family:{Font};font-size:14px;line-height:20px;mso-line-height-rule:exactly;font-weight:600;color:{Text};word-break:break-word">{r.ValueHtml}</td>
            </tr>
            """));
        return
            $"""
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:8px 0 8px"><tr>
            <td bgcolor="{PrimaryLightest}" style="background-color:{PrimaryLightest};border-left:4px solid {Primary};border-radius:8px;padding:14px 20px">
            <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0">{cells}</table>
            </td></tr></table>
            """;
    }

    private static string Step(int number, string title, string description) =>
        $"""
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="margin:0 0 14px"><tr>
        <td width="40" valign="top" style="padding:0">
        <table role="presentation" cellpadding="0" cellspacing="0" border="0"><tr>
        <td width="28" height="28" align="center" valign="middle" bgcolor="{Accent}" style="width:28px;height:28px;background-color:{Accent};border-radius:14px;font-family:{Font};font-size:14px;line-height:28px;mso-line-height-rule:exactly;font-weight:700;color:#ffffff">{number}</td>
        </tr></table>
        </td>
        <td valign="top" style="padding:3px 0 0;font-family:{Font};font-size:14px;line-height:21px;mso-line-height-rule:exactly;color:{SecondaryText}">
        <b style="color:{Text}">{Encode(title)}</b><br>{Encode(description)}
        </td>
        </tr></table>
        """;

    private static string Button(string label, string url) =>
        $"""
        <table role="presentation" cellpadding="0" cellspacing="0" border="0" style="margin:24px 0 20px"><tr><td>
        <!--[if mso]>
        <v:roundrect xmlns:v="urn:schemas-microsoft-com:vml" xmlns:w="urn:schemas-microsoft-com:office:word" href="{Encode(url)}" style="height:48px;v-text-anchor:middle;width:240px;" arcsize="17%" stroke="f" fillcolor="{Primary}">
        <w:anchorlock/>
        <center style="color:#ffffff;font-family:Arial,sans-serif;font-size:16px;font-weight:bold;">{Encode(label)}</center>
        </v:roundrect>
        <![endif]-->
        <!--[if !mso]><!-->
        <a href="{Encode(url)}" target="_blank" style="display:inline-block;background-color:{Primary};border:1px solid {PrimaryDark};border-radius:8px;padding:14px 32px;font-family:{Font};font-size:16px;line-height:20px;font-weight:700;color:#ffffff;text-decoration:none">{Encode(label)}</a>
        <!--<![endif]-->
        </td></tr></table>
        """;

    private static string Layout(string preheader, string appUrl, string content)
    {
        var logoUrl = LogoUrl(appUrl);
        var logoHtml = string.IsNullOrEmpty(logoUrl)
            ? $"""<span style="font-family:{Font};font-size:24px;line-height:42px;font-weight:700;color:{Primary}">FlowERP</span>"""
            : $"""<img src="{Encode(logoUrl)}" width="150" height="42" alt="FlowERP" style="display:block;width:150px;height:auto;max-width:150px;border:0;outline:none;text-decoration:none;font-family:{Font};font-size:24px;line-height:42px;font-weight:700;color:{Primary}">""";

        return $$"""
        <!DOCTYPE html>
        <html lang="en" xmlns="http://www.w3.org/1999/xhtml" xmlns:v="urn:schemas-microsoft-com:vml" xmlns:o="urn:schemas-microsoft-com:office:office">
        <head>
        <meta charset="utf-8">
        <meta name="viewport" content="width=device-width,initial-scale=1">
        <meta http-equiv="X-UA-Compatible" content="IE=edge">
        <meta name="x-apple-disable-message-reformatting">
        <meta name="color-scheme" content="light">
        <meta name="supported-color-schemes" content="light">
        <title>FlowERP</title>
        <!--[if mso]>
        <noscript><xml><o:OfficeDocumentSettings><o:PixelsPerInch>96</o:PixelsPerInch></o:OfficeDocumentSettings></xml></noscript>
        <style>table,td,h1,h2,p,a,span,b{font-family:Arial,sans-serif !important;}</style>
        <![endif]-->
        <style>
        @media only screen and (max-width:520px){
        .em-card{padding:28px 20px 24px !important}
        .em-label{width:100px !important}
        .em-outer{padding:20px 8px !important}
        }
        </style>
        </head>
        <body style="margin:0;padding:0;width:100%;background-color:{{Background}};-webkit-text-size-adjust:100%;-ms-text-size-adjust:100%">
        <div style="display:none;max-height:0;overflow:hidden;mso-hide:all;font-size:1px;line-height:1px;color:{{Background}}">{{Encode(preheader)}}&#8199;&#65279;&#847;&#8199;&#65279;&#847;&#8199;&#65279;&#847;</div>
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" bgcolor="{{Background}}" style="background-color:{{Background}}"><tr><td align="center" class="em-outer" style="padding:32px 12px">
        <!--[if mso]><table role="presentation" width="600" cellpadding="0" cellspacing="0" border="0" align="center"><tr><td><![endif]-->
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0" style="max-width:600px;margin:0 auto">
        <tr><td style="padding:0 8px 20px">
        <a href="{{Encode(appUrl)}}" target="_blank" style="text-decoration:none">{{logoHtml}}</a>
        </td></tr>
        <tr><td bgcolor="#ffffff" class="em-card" style="background-color:#ffffff;border:1px solid {{Border}};border-top:4px solid {{Accent}};border-radius:12px;padding:36px 40px 32px">
        {{content}}
        </td></tr>
        <tr><td style="padding:24px 8px 0">
        <table role="presentation" width="100%" cellpadding="0" cellspacing="0" border="0"><tr>
        <td bgcolor="#ffffff" style="background-color:#ffffff;border:1px solid {{Border}};border-radius:12px;padding:18px 24px;font-family:{{Font}};font-size:14px;line-height:21px;mso-line-height-rule:exactly;color:{{SecondaryText}}">
        <b style="color:{{Text}}">Need help?</b> Read the guides at <a href="{{HelpUrl}}" target="_blank" style="color:{{Accent}};text-decoration:underline;font-weight:600">flowerp.com/docs</a>.
        </td></tr></table>
        </td></tr>
        <tr><td align="center" style="padding:24px 8px 0;font-family:{{Font}};font-size:12px;line-height:18px;mso-line-height-rule:exactly;color:{{SecondaryText}}">
        <a href="{{Encode(appUrl)}}" target="_blank" style="color:{{SecondaryText}};text-decoration:underline">{{Encode(DisplayUrl(appUrl))}}</a>
        &nbsp;·&nbsp;
        <a href="{{HelpUrl}}" target="_blank" style="color:{{SecondaryText}};text-decoration:underline">Dokumentace</a>
        <br>This is an automated message. Please do not reply.
        </td></tr>
        </table>
        <!--[if mso]></td></tr></table><![endif]-->
        </td></tr></table>
        </body>
        </html>
        """;
    }
}
