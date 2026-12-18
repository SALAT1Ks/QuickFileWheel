using System.Globalization;
using System.IO;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClosedXML.Excel;
using CsvHelper;
using QuickFileWheel.Core;
using QuickFileWheel.Models;
using YamlDotNet.Serialization;

namespace QuickFileWheel.Converters;

public enum DataTargetFormat
{
    Csv,
    Json,
    Xlsx,
    Yaml
}

/// <summary>
/// Converts structured tabular datasets between CSV, JSON, XLSX, and YAML formats with UTF-8 Cyrillic support.
/// </summary>
public sealed class DataFormatConverter : IFileConverter
{
    public static readonly HashSet<string> SupportedInputExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".csv", ".json", ".xlsx", ".yaml", ".yml"
    };

    private static readonly JsonSerializerOptions JsonWriteOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly OutputPathService _outputPathService;
    private readonly DataTargetFormat _targetFormat;
    private readonly string _targetExtension;

    public DataFormatConverter(OutputPathService outputPathService, DataTargetFormat targetFormat)
    {
        _outputPathService = outputPathService;
        _targetFormat = targetFormat;
        _targetExtension = targetFormat switch
        {
            DataTargetFormat.Csv => ".csv",
            DataTargetFormat.Json => ".json",
            DataTargetFormat.Xlsx => ".xlsx",
            DataTargetFormat.Yaml => ".yaml",
            _ => throw new ArgumentOutOfRangeException(nameof(targetFormat))
        };

        Id = $"convert.data_to_{targetFormat.ToString().ToLowerInvariant()}";
        ShortLabel = targetFormat.ToString().ToUpperInvariant();
        Description = $"Таблицу в {ShortLabel}";
    }

    public string Id { get; }
    public string ShortLabel { get; }
    public string Description { get; }
    public ActionCategory Category => ActionCategory.Convert;
    public bool RequiresInteractiveUi => false;

    public bool CanHandle(IReadOnlyList<FileItem> files)
    {
        if (files.Count == 0 || !files.All(f => !f.IsDirectory && SupportedInputExtensions.Contains(f.Extension)))
        {
            return false;
        }

        return files.Any(f => !IsSameFormat(f.Extension));
    }

    public Task<ConversionResult> ExecuteAsync(
        IReadOnlyList<FileItem> files,
        ConversionOptions options,
        IProgress<double>? progress,
        CancellationToken ct)
    {
        if (files.Count == 0 || !files.All(f => !f.IsDirectory && SupportedInputExtensions.Contains(f.Extension)))
        {
            return Task.FromResult(ConversionResult.Fail("Выберите поддерживаемые файлы данных (CSV, JSON, XLSX, YAML)."));
        }

        return Task.Run(async () =>
        {
            var outputs = new List<string>(files.Count);
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            for (int i = 0; i < files.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                FileItem file = files[i];

                TabularDataset dataset = await ReadDatasetAsync(file.FullPath, file.Extension, ct).ConfigureAwait(false);
                string outPath = _outputPathService.GetUniqueOutputPath(file.FullPath, _targetExtension, options.OutputDirectory, reserved);

                await WriteDatasetAsync(dataset, outPath, ct).ConfigureAwait(false);
                outputs.Add(outPath);

                progress?.Report((double)(i + 1) / files.Count);
            }

            string summary = outputs.Count == 1
                ? $"Создан файл {Path.GetFileName(outputs[0])}"
                : $"Конвертировано таблиц: {outputs.Count}";

            return ConversionResult.Ok(summary, outputs);
        }, ct);
    }

    private bool IsSameFormat(string ext) => _targetFormat switch
    {
        DataTargetFormat.Csv => ext.Equals(".csv", StringComparison.OrdinalIgnoreCase),
        DataTargetFormat.Json => ext.Equals(".json", StringComparison.OrdinalIgnoreCase),
        DataTargetFormat.Xlsx => ext.Equals(".xlsx", StringComparison.OrdinalIgnoreCase),
        DataTargetFormat.Yaml => ext.Equals(".yaml", StringComparison.OrdinalIgnoreCase) || ext.Equals(".yml", StringComparison.OrdinalIgnoreCase),
        _ => false
    };

    private static async Task<TabularDataset> ReadDatasetAsync(string path, string extension, CancellationToken ct)
    {
        return extension.ToLowerInvariant() switch
        {
            ".csv" => await ReadCsvAsync(path, ct).ConfigureAwait(false),
            ".json" => await ReadJsonAsync(path, ct).ConfigureAwait(false),
            ".xlsx" => ReadXlsx(path, ct),
            ".yaml" or ".yml" => await ReadYamlAsync(path, ct).ConfigureAwait(false),
            _ => throw new NotSupportedException($"Формат {extension} не поддерживается.")
        };
    }

    private static async Task<TabularDataset> ReadCsvAsync(string path, CancellationToken ct)
    {
        var options = new CsvReaderOptions
        {
            HasHeader = true
        };

        using var csv = CsvReader.FromFile(path, options);
        await csv.ReadHeaderAsync(ct).ConfigureAwait(false);

        List<string> headers = BuildUniqueColumnNames(csv.Headers.ToArray());
        var rows = new List<Dictionary<string, object?>>();

        while (await csv.ReadAsync(ct).ConfigureAwait(false))
        {
            ct.ThrowIfCancellationRequested();
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int c = 0; c < headers.Count; c++)
            {
                row[headers[c]] = csv.GetString(c);
            }
            rows.Add(row);
        }

        return new TabularDataset(headers, rows);
    }

    private static async Task<TabularDataset> ReadJsonAsync(string path, CancellationToken ct)
    {
        await using var stream = File.OpenRead(path);
        using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct).ConfigureAwait(false);

        var elements = new List<JsonElement>();
        if (doc.RootElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("JSON должен быть массивом плоских объектов.");
                }
                elements.Add(item);
            }
        }
        else if (doc.RootElement.ValueKind == JsonValueKind.Object)
        {
            elements.Add(doc.RootElement);
        }
        else
        {
            throw new InvalidDataException("JSON должен содержать массив объектов или объект.");
        }

        var columns = new List<string>();
        var columnSet = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Dictionary<string, object?>>(elements.Count);

        foreach (JsonElement elem in elements)
        {
            ct.ThrowIfCancellationRequested();
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (JsonProperty prop in elem.EnumerateObject())
            {
                if (columnSet.Add(prop.Name))
                {
                    columns.Add(prop.Name);
                }

                row[prop.Name] = ExtractJsonValue(prop.Value);
            }
            rows.Add(row);
        }

        NormalizeRowColumns(columns, rows);
        return new TabularDataset(columns, rows);
    }

    private static TabularDataset ReadXlsx(string path, CancellationToken ct)
    {
        using var workbook = new XLWorkbook(path);
        IXLWorksheet? worksheet = workbook.Worksheets.FirstOrDefault();
        IXLRange? range = worksheet?.RangeUsed();
        if (range is null)
        {
            return new TabularDataset([], []);
        }

        int rowCount = range.RowCount();
        int colCount = range.ColumnCount();
        if (rowCount == 0 || colCount == 0)
        {
            return new TabularDataset([], []);
        }

        var rawHeaders = new string[colCount];
        IXLRangeRow headerRow = range.FirstRow();
        for (int c = 1; c <= colCount; c++)
        {
            rawHeaders[c - 1] = headerRow.Cell(c).GetFormattedString().Trim();
        }

        List<string> columns = BuildUniqueColumnNames(rawHeaders);
        var rows = new List<Dictionary<string, object?>>(Math.Max(0, rowCount - 1));

        for (int r = 2; r <= rowCount; r++)
        {
            ct.ThrowIfCancellationRequested();
            IXLRangeRow xlRow = range.Row(r);
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (int c = 1; c <= colCount; c++)
            {
                row[columns[c - 1]] = ExtractXlCellValue(xlRow.Cell(c));
            }
            rows.Add(row);
        }

        return new TabularDataset(columns, rows);
    }

    private static async Task<TabularDataset> ReadYamlAsync(string path, CancellationToken ct)
    {
        string yamlContent = await File.ReadAllTextAsync(path, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(yamlContent))
        {
            return new TabularDataset([], []);
        }

        var deserializer = new DeserializerBuilder().Build();
        object? parsed = deserializer.Deserialize<object>(yamlContent);

        var objectItems = new List<IDictionary<object, object>>();
        if (parsed is IList<object?> list)
        {
            foreach (object? item in list)
            {
                if (item is IDictionary<object, object> dict)
                {
                    objectItems.Add(dict);
                }
                else
                {
                    throw new InvalidDataException("YAML должен содержать список объектов (mapping) для табличной конвертации.");
                }
            }
        }
        else if (parsed is IDictionary<object, object> singleDict)
        {
            objectItems.Add(singleDict);
        }
        else if (parsed is not null)
        {
            throw new InvalidDataException("YAML должен содержать список объектов или словарь ключ-значение.");
        }

        var columns = new List<string>();
        var columnSet = new HashSet<string>(StringComparer.Ordinal);
        var rows = new List<Dictionary<string, object?>>(objectItems.Count);

        foreach (IDictionary<object, object> dict in objectItems)
        {
            ct.ThrowIfCancellationRequested();
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (KeyValuePair<object, object> kv in dict)
            {
                string key = Convert.ToString(kv.Key, CultureInfo.InvariantCulture) ?? string.Empty;
                if (columnSet.Add(key))
                {
                    columns.Add(key);
                }

                row[key] = kv.Value;
            }
            rows.Add(row);
        }

        NormalizeRowColumns(columns, rows);
        return new TabularDataset(columns, rows);
    }

    private Task WriteDatasetAsync(TabularDataset dataset, string outPath, CancellationToken ct)
    {
        return _targetFormat switch
        {
            DataTargetFormat.Csv => WriteCsvAsync(dataset, outPath, ct),
            DataTargetFormat.Json => WriteJsonAsync(dataset, outPath, ct),
            DataTargetFormat.Xlsx => WriteXlsxAsync(dataset, outPath, ct),
            DataTargetFormat.Yaml => WriteYamlAsync(dataset, outPath, ct),
            _ => throw new NotSupportedException()
        };
    }

    private static async Task WriteCsvAsync(TabularDataset dataset, string outPath, CancellationToken ct)
    {
        await using var stream = new FileStream(outPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using var csv = CsvWriter.Create(stream, CsvWriterOptions.Default, leaveOpen: false);

        foreach (string col in dataset.Columns)
        {
            csv.WriteField(col);
        }
        await csv.EndRecordAsync(ct).ConfigureAwait(false);

        foreach (Dictionary<string, object?> row in dataset.Rows)
        {
            ct.ThrowIfCancellationRequested();
            foreach (string col in dataset.Columns)
            {
                row.TryGetValue(col, out object? val);
                csv.WriteField(FormatValueAsString(val));
            }
            await csv.EndRecordAsync(ct).ConfigureAwait(false);
        }

        await csv.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task WriteJsonAsync(TabularDataset dataset, string outPath, CancellationToken ct)
    {
        string json = JsonSerializer.Serialize(dataset.Rows, JsonWriteOptions);
        await File.WriteAllTextAsync(outPath, json, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
    }

    private static Task WriteXlsxAsync(TabularDataset dataset, string outPath, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var workbook = new XLWorkbook();
        IXLWorksheet worksheet = workbook.Worksheets.Add("Data");

        for (int c = 0; c < dataset.Columns.Count; c++)
        {
            IXLCell headerCell = worksheet.Cell(1, c + 1);
            headerCell.Value = dataset.Columns[c];
            headerCell.Style.Font.Bold = true;
        }

        for (int r = 0; r < dataset.Rows.Count; r++)
        {
            ct.ThrowIfCancellationRequested();
            Dictionary<string, object?> row = dataset.Rows[r];
            for (int c = 0; c < dataset.Columns.Count; c++)
            {
                row.TryGetValue(dataset.Columns[c], out object? val);
                worksheet.Cell(r + 2, c + 1).Value = ToXlCellValue(val);
            }
        }

        if (dataset.Columns.Count > 0)
        {
            worksheet.Columns(1, dataset.Columns.Count).AdjustToContents(1, 50);
        }

        workbook.SaveAs(outPath);
        return Task.CompletedTask;
    }

    private static async Task WriteYamlAsync(TabularDataset dataset, string outPath, CancellationToken ct)
    {
        var serializer = new SerializerBuilder().Build();
        string yaml = serializer.Serialize(dataset.Rows);
        await File.WriteAllTextAsync(outPath, yaml, ConverterHelpers.Utf8NoBom, ct).ConfigureAwait(false);
    }

    private static List<string> BuildUniqueColumnNames(IReadOnlyList<string> rawHeaders)
    {
        var result = new List<string>(rawHeaders.Count);
        var used = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < rawHeaders.Count; i++)
        {
            string baseName = string.IsNullOrWhiteSpace(rawHeaders[i]) ? $"Column{i + 1}" : rawHeaders[i].Trim();
            string candidate = baseName;
            int suffix = 2;
            while (!used.Add(candidate))
            {
                candidate = $"{baseName} ({suffix++})";
            }

            result.Add(candidate);
        }

        return result;
    }

    private static void NormalizeRowColumns(List<string> columns, List<Dictionary<string, object?>> rows)
    {
        foreach (Dictionary<string, object?> row in rows)
        {
            foreach (string col in columns)
            {
                row.TryAdd(col, null);
            }
        }
    }

    private static object? ExtractJsonValue(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.String => elem.GetString(),
        JsonValueKind.Number => elem.TryGetInt64(out long l) ? l : elem.TryGetDouble(out double d) ? d : elem.GetRawText(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => elem.GetRawText()
    };

    private static object? ExtractXlCellValue(IXLCell cell)
    {
        if (cell.Value.IsBlank) return null;
        if (cell.Value.IsBoolean) return cell.Value.GetBoolean();
        if (cell.Value.IsNumber)
        {
            double d = cell.Value.GetNumber();
            if (Math.Abs(d % 1.0) < 1e-12 && d is >= long.MinValue and <= long.MaxValue)
            {
                return (long)d;
            }
            return d;
        }
        if (cell.Value.IsDateTime) return cell.Value.GetDateTime().ToString("O", CultureInfo.InvariantCulture);
        return cell.GetFormattedString();
    }

    private static XLCellValue ToXlCellValue(object? val) => val switch
    {
        null => Blank.Value,
        bool b => b,
        int i => i,
        long l => l,
        double d => d,
        float f => f,
        decimal m => (double)m,
        _ => FormatValueAsString(val)
    };

    private static string FormatValueAsString(object? val) => val switch
    {
        null => string.Empty,
        bool b => b ? "true" : "false",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => val.ToString() ?? string.Empty
    };

    private sealed record TabularDataset(List<string> Columns, List<Dictionary<string, object?>> Rows);
}
