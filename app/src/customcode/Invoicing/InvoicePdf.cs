namespace FlowERP;

using System;
using System.Collections.Generic;
using System.Linq;

public static class InvoicePdf
{
    public static Func<InvoiceDocument, byte[]> LocalFallback;

    public static Func<InvoiceDocument, byte[]> Fallback => LocalFallback ?? (Outbound.TestMode ? OnePage : null);

    public static byte[] Render(InvoiceDocument doc)
    {
        try
        {
            return App.Tools.Pdf.GenerateFromHtml(doc.Html(forPdf: true), orientation: PdfTool.Orientation.Portrait);
        }
        catch (Exception ex) when (Fallback != null)
        {
            App.Log.Warning($"InvoicePdf: the PDF conversion failed for {doc.Number} - the test writer renders it ({ex.Message}).");
            return Fallback(doc);
        }
    }

    public static byte[] FromHtml(string html, string number)
    {
        try
        {
            return App.Tools.Pdf.GenerateFromHtml(html, orientation: PdfTool.Orientation.Portrait);
        }
        catch (Exception ex) when (Outbound.TestMode)
        {
            App.Log.Warning($"InvoicePdf: the PDF conversion failed for {number} - the test writer renders it ({ex.Message}).");
            return OnePage(number);
        }
    }

    public static byte[] OnePage(InvoiceDocument d) => OnePage(d?.Number);

    public static byte[] OnePage(string number)
    {
        var text = new string(("FlowERP test PDF " + (number ?? "")).Select(ch => ch < 128 && char.IsLetterOrDigit(ch) || ch == ' ' || ch == '-' ? ch : '_').ToArray());
        var content = "BT /F1 12 Tf 72 770 Td (" + text + ") Tj ET";
        var objects = new[]
        {
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R] /Count 1 >>",
            "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >>",
            "<< /Length " + content.Length + " >>\nstream\n" + content + "\nendstream",
            "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>",
        };
        var pdf = new System.Text.StringBuilder("%PDF-1.4\n");
        var offsets = new List<int>();
        for (var i = 0; i < objects.Length; i++)
        {
            offsets.Add(pdf.Length);
            pdf.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n");
        }
        var xref = pdf.Length;
        pdf.Append("xref\n0 ").Append(objects.Length + 1).Append("\n0000000000 65535 f \n");
        foreach (var offset in offsets)
            pdf.Append(offset.ToString("D10")).Append(" 00000 n \n");
        pdf.Append("trailer\n<< /Size ").Append(objects.Length + 1).Append(" /Root 1 0 R >>\nstartxref\n").Append(xref).Append("\n%%EOF\n");
        return System.Text.Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
