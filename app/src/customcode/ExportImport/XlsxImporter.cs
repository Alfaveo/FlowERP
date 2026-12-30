namespace FlowERP;

using ExcelDataReader;
using System.Reflection;
using System.Globalization;
using System.Text.RegularExpressions;

public class XlsxImporter
{
    public static void ValidateDuplicatesInImport<T, Tresult>(IEnumerable<T> import, Func<T, Tresult> getIdentifier)
    {
        var duplicatesInImport = import
                .GroupBy(getIdentifier)
                .Where(g => g.Count() > 1)
                .Select(g => new { g.Key, count = g.Count() })
                .ToList();

        if (duplicatesInImport.Any())
        {
            throw new BusinessException(App.Translations.MsgExpDuplicateIdentifiers + $"\n\n {string.Join(",\n\n", duplicatesInImport)}");
        }
    }

    public static IEnumerable<T> ImportData<T>(IDocument document) where T : new()
    {

        var content = document?.GetLatestRevision()?.Content
            ?? throw new BusinessException(App.Translations.MsgExpChooseFile);
        List<T> records = new();

        if (content.Length == 0)
            return records;

        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);

        using var excelStream = new MemoryStream(content);
        using var reader = ExcelReaderFactory.CreateReader(excelStream);

        if (reader.ResultsCount == 0)
        {
            App.Log.Warning("Error: No worksheets in the file.");
            return records;
        }

        var properties = typeof(T).GetProperties(BindingFlags.Public | BindingFlags.Instance);
        Dictionary<int, PropertyInfo> propertyMappings = null;
        var headers = new Dictionary<int, string>();
        int rowNum = 0;

        while (reader.Read())
        {
            rowNum++;

            if (propertyMappings == null)
            {
                if (IsEmptyRow(reader))
                    continue;

                propertyMappings = MapHeader<T>(reader, properties, headers);
                if (!propertyMappings.Any())
                {
                    App.Log.Warning("No valid column headers found in the Excel file that match entity properties.");
                    return records;
                }

                continue;
            }

            if (TryReadRecord(reader, propertyMappings, headers, rowNum, out T record))
                records.Add(record);
        }

        if (propertyMappings == null)
            App.Log.Warning("No data found in the worksheet.");

        return records;
    }

    private static Dictionary<int, PropertyInfo> MapHeader<T>(IExcelDataReader reader, PropertyInfo[] properties, Dictionary<int, string> headers)
    {
        var propertyMappings = new Dictionary<int, PropertyInfo>();
        List<string> unmatchedColumns = new();

        for (int col = 0; col < reader.FieldCount; col++)
        {
            string header = ToText(reader.GetValue(col))?.Trim();
            if (string.IsNullOrEmpty(header))
                continue;

            headers[col] = header;
            string cleanedHeader = Regex.Replace(header, @"[^\p{L}\p{N}]", "");
            var matchingProperty = properties.FirstOrDefault(p =>
                Regex.Replace(ColumnName(p), @"[^\p{L}\p{N}]", "").Equals(cleanedHeader, StringComparison.OrdinalIgnoreCase));

            if (matchingProperty != null)
                propertyMappings.Add(col, matchingProperty);
            else
                unmatchedColumns.Add(cleanedHeader);
        }

        if (unmatchedColumns.Any())
        {
            App.Log.Warning($"The Excel file contains {unmatchedColumns.Count} column(s) that don't match any properties in the target type '{typeof(T).Name}'. ", new
            {
                AvailableProperties = properties.Select(ColumnName),
                UnmatchedColumns = unmatchedColumns
            });
        }

        return propertyMappings;
    }

    private static string ColumnName(PropertyInfo p) => p.GetCustomAttribute<ExcelColumnAttribute>()?.Name ?? p.Name;

    private static bool TryReadRecord<T>(IExcelDataReader reader, Dictionary<int, PropertyInfo> propertyMappings, Dictionary<int, string> headers, int rowNum, out T record) where T : new()
    {
        record = new();
        bool rowProcessed = false;

        foreach (var mapping in propertyMappings)
        {
            int col = mapping.Key;
            PropertyInfo prop = mapping.Value;
            object value = col < reader.FieldCount ? reader.GetValue(col) : null;

            if (IsEmpty(value))
                continue;

            try
            {
                prop.SetValue(record, ConvertCell(value, prop.PropertyType, headers[col]));
                rowProcessed = true;
            }
            catch (Exception e)
            {
                App.Log.Warning($"Warning: Error converting cell (Row {rowNum}, Col {col + 1}, Value: '{ToText(value)}') to type {prop.PropertyType.Name} for property '{prop.Name}': {e.Message}");
            }
        }

        return rowProcessed;
    }

    private static bool IsEmpty(object value) =>
        value == null || value is DBNull || (value is string s && string.IsNullOrWhiteSpace(s));

    private static bool IsEmptyRow(IExcelDataReader reader)
    {
        for (int col = 0; col < reader.FieldCount; col++)
        {
            if (!IsEmpty(reader.GetValue(col)))
                return false;
        }
        return true;
    }

    private static string ToText(object value) => value switch
    {
        null or DBNull => null,
        string s => s,
        double d => d.ToString(CultureInfo.InvariantCulture),
        DateTime dt => dt.TimeOfDay == TimeSpan.Zero
            ? dt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : dt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString()
    };

    private static object ConvertCell(object value, Type type, string header)
    {
        if (type == typeof(string))
            return ToText(value);

        if (type == typeof(decimal))
            return value is string s ? ParseDecimal(s) : System.Convert.ToDecimal(value, CultureInfo.InvariantCulture);

        if (type == typeof(int))
            return value is string si ? (int)ParseDecimal(si) : System.Convert.ToInt32(value, CultureInfo.InvariantCulture);

        if (type == typeof(long))
            return value is string sl ? (long)ParseDecimal(sl) : System.Convert.ToInt64(value, CultureInfo.InvariantCulture);

        if (type == typeof(double))
            return value is string sd ? (double)ParseDecimal(sd) : System.Convert.ToDouble(value, CultureInfo.InvariantCulture);

        if (type == typeof(bool))
        {
            return value switch
            {
                bool b => b,
                double d => d != 0,
                string s when bool.TryParse(s.Trim(), out var b) => b,
                string s => s.Trim() == "1",
                _ => System.Convert.ToBoolean(value, CultureInfo.InvariantCulture)
            };
        }

        if (type == typeof(DateTime))
        {
            return value switch
            {
                DateTime dt => dt,
                double d => DateTime.FromOADate(d),
                string s when DateTime.TryParse(s, CultureInfo.CurrentCulture, DateTimeStyles.None, out var dt) => dt,
                string s => DateTime.Parse(s, CultureInfo.InvariantCulture),
                _ => System.Convert.ToDateTime(value, CultureInfo.InvariantCulture)
            };
        }

        App.Log.Warning($"Warning: Unhandled property type '{type.Name}' for column '{header}'. Attempting generic conversion.");
        return System.Convert.ChangeType(value, type, CultureInfo.InvariantCulture);
    }

    private static decimal ParseDecimal(string text)
    {
        var normalized = text.Trim().Replace(" ", "").Replace("\u00A0", "").Replace("\u202F", "");
        normalized = normalized.Contains('.') ? normalized.Replace(",", "") : normalized.Replace(',', '.');
        return decimal.Parse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture);
    }
}
