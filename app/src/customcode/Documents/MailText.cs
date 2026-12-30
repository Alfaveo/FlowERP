namespace FlowERP;

using System.Collections.Generic;

public static class MailText
{
    public sealed record Run(string Text, bool IsLink = false, bool IsBreak = false);

    public static List<Run> Runs(string paragraph, string link)
    {
        var runs = new List<Run>();
        var lines = (paragraph ?? "").Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
                runs.Add(new Run("", IsBreak: true));
            var parts = string.IsNullOrEmpty(link) ? new[] { lines[i] } : lines[i].Split(link);
            for (var j = 0; j < parts.Length; j++)
            {
                if (j > 0)
                    runs.Add(new Run(link, IsLink: true));
                if (parts[j].Length > 0)
                    runs.Add(new Run(parts[j]));
            }
        }
        return runs;
    }

    public static string Enc(string s) => (s ?? "").Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
}
