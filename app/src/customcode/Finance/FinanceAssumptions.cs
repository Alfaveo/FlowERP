namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class FinanceAssumptions
{

    public sealed class Row
    {
        public Guid Id;
        public bool Income, Salary;

        public bool Netted, Replaced;
        public Guid? Company;

        public DateTime Day, Month;

        public decimal Gross;
    }

    public enum State { Open, Paid, Closed }

    public sealed class Part { public Guid Row; public DateTime Day; public decimal Amount; }

    public sealed class Result
    {
        public readonly Dictionary<Guid, State> States = new Dictionary<Guid, State>();
        public readonly List<Part> Parts = new List<Part>();
        public State Of(Guid id) => States.TryGetValue(id, out var s) ? s : State.Open;
    }

    private const decimal Enough = 0.9m;
    private const decimal SameAmount = 0.01m;
    private const int NearDays = 10;

    private const int LevyDay = 20;

    private sealed class Movement
    {
        public DateTime Day;
        public DateTime? Period;
        public string Class;
        public decimal Amount;
        public Guid? Company;
        public bool Used, Document;
    }

    public static DateTime OpenFrom(AppDatabase db, Tenant tenant)
    {
        var closed = Fin.SettingsOf(db, tenant)?.FinanceClosedThrough;
        var previous = Fin.ThisMonth.AddMonths(-1);
        return closed == null || Fin.MonthOf(closed.Value) < previous ? previous : Fin.ThisMonth;
    }

    public static Result Of(AppDatabase db, Tenant tenant, DateTime openingDate, IEnumerable<Row> planned)
    {
        var result = new Result();
        var rows = planned.ToList();
        if (rows.Count == 0) return result;
        var openFrom = OpenFrom(db, tenant);
        foreach (var r in rows.Where(r => Fin.MonthOf(r.Day) < openFrom)) result.States[r.Id] = State.Closed;
        rows = rows.Where(r => Fin.MonthOf(r.Day) >= openFrom && r.Gross > 0m).ToList();
        foreach (var r in rows.Where(r => r.Replaced && r.Day <= Clock.Today)) result.States[r.Id] = State.Closed;
        rows.RemoveAll(r => result.States.ContainsKey(r.Id));
        if (rows.Count == 0) return result;

        var bank = Scope.OfTenant(db, tenant, db.BankMovementSet);
        var since = Fin.ThisMonth.AddMonths(-1);
        if (!bank.Any(m => m.Date >= since))
        {
            foreach (var r in rows.Where(r => r.Day <= openingDate)) result.States[r.Id] = State.Paid;
            return result;
        }

        var first = bank.Min(m => m.Date).Date;
        foreach (var r in rows.Where(r => r.Day < first)) result.States[r.Id] = State.Paid;

        var from = openFrom.AddDays(-NearDays);
        var movements = bank.Where(m => m.Date >= from)
            .Select(m => new { m.Date, m.Period, m.Class, m.AmountBase, Company = (Guid?)m.Company.Id, Document = m.OutgoingInvoice != null || m.IncomingInvoice != null }).ToList()
            .Where(m => m.Class != FinanceBank.Internal && m.Class != FinanceBank.Fx && m.Class != FinanceBank.Own && m.Class != FinanceBank.Vat)
            .Select(m => new Movement { Day = m.Date.Date, Period = m.Period, Class = m.Class, Amount = m.AmountBase, Company = m.Company, Document = m.Document })
            .OrderBy(m => m.Day).ToList();
        List<Row> Left() => rows.Where(r => result.Of(r.Id) == State.Open).ToList();

        foreach (var month in Left().Where(r => r.Salary && !r.Income).GroupBy(r => Fin.MonthOf(r.Day)))
        {
            var of = new HashSet<DateTime>(month.Select(r => Fin.MonthOf(r.Month)));
            var paid = Take(movements.Where(m => !m.Document && m.Class == FinanceBank.Salary && m.Amount < 0m
                && (m.Period.HasValue ? of.Contains(Fin.MonthOf(m.Period.Value)) : Fin.MonthOf(m.Day) == month.Key)));

            var enough = Clock.Today > Fin.DayIn(month.Key, LevyDay) ? Enough : 1m;
            if (paid >= month.Sum(r => r.Gross) * enough)
                foreach (var r in month) result.States[r.Id] = State.Paid;
            else
                foreach (var r in month.OrderBy(r => r.Day))
                {
                    var part = Math.Min(paid, r.Gross);
                    if (part > 0m) result.Parts.Add(new Part { Row = r.Id, Day = r.Day, Amount = part });
                    paid -= part;
                }
        }
        bool Near(Movement m, Row r) => !m.Used && m.Class != FinanceBank.Salary && !(m.Document && r.Netted) && m.Amount > 0m == r.Income
            && Math.Abs(Math.Abs(m.Amount) - r.Gross) <= Math.Max(1m, r.Gross * SameAmount) && Math.Abs((m.Day - r.Day).TotalDays) <= NearDays;
        void SameAmountNear(IEnumerable<Row> of, Func<Movement, Row, bool> also)
        {
            foreach (var r in of.OrderBy(r => r.Day))
            {
                var same = movements.Where(m => Near(m, r) && also(m, r)).OrderBy(m => Math.Abs((m.Day - r.Day).TotalDays)).FirstOrDefault();
                if (same == null) continue;
                same.Used = true;
                result.States[r.Id] = State.Paid;
            }
        }
        SameAmountNear(Left().Where(r => !r.Salary && r.Company.HasValue), (m, r) => m.Company == r.Company);

        foreach (var of in Left().Where(r => !r.Salary && r.Company.HasValue).GroupBy(r => (Month: Fin.MonthOf(r.Day), Company: r.Company.Value, r.Income)))
        {
            var paid = Take(movements.Where(m => !m.Used && !m.Document && m.Class != FinanceBank.Salary && m.Company == of.Key.Company
                && m.Amount > 0m == of.Key.Income && Fin.MonthOf(m.Day) == of.Key.Month));
            foreach (var r in of.OrderBy(r => r.Day))
            {
                if (paid <= 0m) break;
                var part = Math.Min(paid, r.Gross);
                if (r.Income || part >= r.Gross * Enough) result.States[r.Id] = State.Paid;
                else result.Parts.Add(new Part { Row = r.Id, Day = r.Day, Amount = part });
                paid -= part;
            }
        }
        SameAmountNear(Left().Where(r => !r.Salary && !result.Parts.Any(p => p.Row == r.Id)), (m, r) => true);
        return result;
    }

    private static decimal Take(IEnumerable<Movement> payments)
    {
        var sum = 0m;
        foreach (var m in payments.ToList()) { m.Used = true; sum += Math.Abs(m.Amount); }
        return sum;
    }
}
