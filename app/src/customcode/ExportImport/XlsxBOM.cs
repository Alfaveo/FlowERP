namespace FlowERP;

public class XlsxBOM
{
    [ExcelColumn("Output")]
    public string Output { get; set; }

    [ExcelColumn("Output Weight")]
    public string OutputWeight { get; set; }

    [ExcelColumn("Output Qty")]
    public decimal OutputQty { get; set; }

    [ExcelColumn("Output Description")]
    public string OutputDescription { get; set; }

    [ExcelColumn("Input")]
    public string Input { get; set; }

    [ExcelColumn("Input Qty")]
    public decimal InputQty { get; set; }

    [ExcelColumn("Input Description")]
    public string InputDescription { get; set; }
}
