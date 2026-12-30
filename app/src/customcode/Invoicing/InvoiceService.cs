namespace FlowERP;

using System.Threading;

public class InvoiceService(Alfaveo.FaktApp.Client.Client.Abstractions.IFaktAppClient faktApp)
{
    private static async System.Threading.Tasks.Task<T> ExecAsync<T>(Func<System.Threading.Tasks.Task<T>> action)
    {
        try
        {
            return await action();
        }
        catch (Alfaveo.FaktApp.Client.Client.Http.FaktAppApiException ex)
        {
            App.Log.Error(ex.Message);
            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (Alfaveo.FaktApp.Client.Client.Http.FaktAppClientException ex)
        {
            App.Log.Error(ex.Message);
            throw new InvalidOperationException(ex.Message, ex);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            App.Log.Error(ex.Message);
            throw new InvalidOperationException(ex.Message, ex);
        }
    }

    private static System.Threading.Tasks.Task<int> ExecAsync(Func<System.Threading.Tasks.Task> action)
        => ExecAsync(async () => { await action(); return 0; });

    private static InvalidOperationException Refused(string call, string message)
    {
        App.Log.Warning($"[FaktApp] {call} refused: {PartnerHttp.Short(message)}");
        var plain = PartnerHttp.PlainText(message);
        return new InvalidOperationException(plain.Length > 0 ? plain : App.Translations.MsgIntFaktAppRefusedNoMessage);
    }

    public async System.Threading.Tasks.Task<Alfaveo.FaktApp.Client.Documents.Invoice> CreateOutgoingAsync(Alfaveo.FaktApp.Client.Documents.OutgoingInvoice dto, CancellationToken ct = default)
    {
        App.Log.Debug($"[FaktApp] CreateOutgoingInvoice externalId={dto.ExternalId}");
        Alfaveo.FaktApp.Client.Client.Results.FaktAppResult<Alfaveo.FaktApp.Client.Documents.Invoice> result =
            await faktApp.OutgoingInvoices.CreateAsync(dto, ct);

        if (!result.Success || result.Item is null)
        {
            App.Log.Error($"[FaktApp] CreateOutgoingInvoice failed externalId={dto.ExternalId}: {result.Message}");
            throw Refused("CreateOutgoingInvoice", result.Message);
        }

        return result.Item;
    }

    public async System.Threading.Tasks.Task UpdateOutgoingInvoiceStateAsync(Alfaveo.FaktApp.Client.Documents.Invoice dto, CancellationToken ct = default)
    {
        Alfaveo.FaktApp.Client.Client.Results.FaktAppResult<Alfaveo.FaktApp.Client.Documents.Invoice> result =
            await faktApp.OutgoingInvoices.UpdateStateAsync(dto.Id, dto.ExternalId, dto.Data.DocumentState, ct);

        if (!result.Success)
            throw Refused("UpdateOutgoingInvoiceState", result.Message);
    }

    public async System.Threading.Tasks.Task<System.Collections.Generic.IReadOnlyList<Alfaveo.FaktApp.Client.Documents.Invoice>> ListIncomingAsync(int limit, CancellationToken ct = default)
    {
        var result = await faktApp.IncomingInvoices.ListAsync(new Alfaveo.FaktApp.Client.Client.Queries.ListQuery { Limit = limit }, ct);
        if (!result.Success)
            throw Refused("ListIncoming", result.Message);
        return result.Items ?? new System.Collections.Generic.List<Alfaveo.FaktApp.Client.Documents.Invoice>();
    }

    public async System.Threading.Tasks.Task<Alfaveo.FaktApp.Client.Documents.Invoice> GetOutgoingAsync(string id, CancellationToken ct = default)
    {
        var result = await faktApp.OutgoingInvoices.GetAsync(id, ct);
        if (!result.Success || result.Item is null)
            throw Refused("GetOutgoing", result.Message);
        return result.Item;
    }

    public async System.Threading.Tasks.Task<Alfaveo.FaktApp.Client.Documents.Invoice> GetIncomingAsync(string id, CancellationToken ct = default)
    {
        var result = await faktApp.IncomingInvoices.GetAsync(id, ct);
        if (!result.Success || result.Item is null)
            throw Refused("GetIncoming", result.Message);
        return result.Item;
    }
}
