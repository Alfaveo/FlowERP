namespace FlowERP;

public static class InvoicingAppClient
{
    public static readonly System.Text.Json.JsonSerializerOptions SerializerOptions =
            new System.Text.Json.JsonSerializerOptions
            {
                PropertyNameCaseInsensitive = true,
                Converters =
                { { new Alfaveo.FaktApp.Client.Client.Http.TolerantEnumConverter(throwOnInvalid: true) } }
            };
}
