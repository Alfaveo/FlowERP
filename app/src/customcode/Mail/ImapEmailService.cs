namespace FlowERP;

using System;
using MimeKit;
using MailKit.Net.Imap;
using MailKit;
using MailKit.Security;
using Microsoft.Identity.Client;

public class ImapEmailService
{
    private static ImapClient CreateConnectedClientOffice365(Settings settings)
    {
        var client = new ImapClient();
        try
        {
            if (string.IsNullOrEmpty(settings.O365ClientId) ||
                string.IsNullOrEmpty(settings.O365ClientSecret) ||
                string.IsNullOrEmpty(settings.O365TenantId) ||
                string.IsNullOrEmpty(settings.O365Email))
                throw new BusinessException("Office 365 IMAP configuration is incomplete. Please fill in all O365 credentials.");

            client.Connect("outlook.office365.com", 993, SecureSocketOptions.SslOnConnect);

            var confidentialClientApplication = ConfidentialClientApplicationBuilder
                .Create(settings.O365ClientId)
                .WithClientSecret(settings.O365ClientSecret)
                .WithAuthority(new Uri("https://login.microsoftonline.com/" + settings.O365TenantId + "/v2.0"))
                .Build();

            var authToken = confidentialClientApplication
                .AcquireTokenForClient(["https://outlook.office365.com/.default"])
                .ExecuteAsync().Result;

            client.Authenticate(new SaslMechanismOAuth2(settings.O365Email, authToken.AccessToken));

            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static void DisconnectClient(ImapClient client, string logContext)
    {
        try { client?.Disconnect(true); }
        catch (Exception ex) { App.Log.Error($"{logContext}: disconnect error - {ex.Message}"); }
        client?.Dispose();
    }

    public static string SaveToSent(Settings settings, MimeMessage message)
    {
        var folderName = (settings?.ImapSentFolder ?? "").Trim();
        if (settings == null || message == null || folderName.Length == 0)
            return null;
        var office365 = settings.ConnectionType == ConnectionType.OFFICE365;
        if (!office365 && string.IsNullOrWhiteSpace(settings.ImapServer))
            return null;
        if (office365 && string.IsNullOrWhiteSpace(settings.O365ClientId))
            return null;
        ImapClient client = null;
        try
        {
            if (office365 ? !Outbound.HostAllowed("outlook.office365.com") : !Outbound.HostAllowed(settings.ImapServer))
                throw new InvalidOperationException($"a local run saves the copy only to a mailbox on localhost, not {(office365 ? "Office 365" : settings.ImapServer)}");

            client = office365 ? CreateConnectedClientOffice365(settings) : CreateConnectedClientForSent(settings);
            var folder = FindFolder(client, folderName);

            folder.Append(new AppendRequest(message, MessageFlags.Seen) { InternalDate = message.Date });
            App.Log.Info($"IMAP: the mail {message.MessageId} saved to '{folder.FullName}'.");
            return $"saved to the folder '{folder.FullName}'";
        }
        catch (Exception ex)
        {
            var reason = (ex.InnerException ?? ex).Message;
            App.Log.Warning($"IMAP: the mail {message.MessageId} was sent, but its copy was not saved to '{folderName}': {reason}");
            return $"not saved to '{folderName}' - {reason}";
        }
        finally
        {
            DisconnectClient(client, "IMAP save to Sent");
        }
    }

    private static ImapClient CreateConnectedClientForSent(Settings settings)
    {
        var client = new ImapClient();
        client.Timeout = 10_000;
        try
        {
            client.Connect(settings.ImapServer.Trim(), (int)settings.ImapPort, SecureSocketOptions.Auto);
            client.Authenticate(settings.ImapLogin, settings.ImapPassword);
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
    }

    private static IMailFolder FindFolder(ImapClient client, string name)
    {
        try
        {
            return client.GetFolder(name);
        }
        catch (FolderNotFoundException)
        {
            var sent = (client.Capabilities & (ImapCapabilities.SpecialUse | ImapCapabilities.XList)) != 0
                ? client.GetFolder(SpecialFolder.Sent)
                : null;
            return sent ?? throw new InvalidOperationException($"the mailbox has no folder '{name}'");
        }
    }
}
