namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;

public static class CompanyRegistry
{

    public static HttpClient Client(string url, params (string Name, string Value)[] headers)
    {
        var client = new HttpClient(Outbound.Guard("the company registry")) { BaseAddress = new Uri(url) };
        foreach (var (name, value) in headers)
            client.DefaultRequestHeaders.Add(name, value);
        return client;
    }

    public static void PickByName<T>(AppDatabase db, Company company, IReadOnlyList<T> hits, Action<T> pickOne, Func<T, TemporaryCompany> candidate)
    {
        if (hits == null || hits.Count == 0)
            return;
        if (hits.Count == 1)
        {
            pickOne(hits[0]);
        }
        else
        {
            ClearCandidates(db, company);
            foreach (var hit in hits)
            {
                var c = candidate(hit);
                c.Company = company;
                db.TemporaryCompanySet.Add(c);
            }
        }
        db.SaveChanges();
    }

    public static void ClearCandidates(AppDatabase db, Company company) =>
        db.TemporaryCompanySet.DeleteRange(db.TemporaryCompanySet.Where(x => x.Company == company));

    public static string Compact(string s) => string.Concat((s ?? "").Where(c => !char.IsWhiteSpace(c)));
}
