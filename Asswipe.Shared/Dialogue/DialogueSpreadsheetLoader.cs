using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Asswipe.Shared.YAML;

namespace Asswipe.Shared.Dialogue;

/// <summary>
/// Loads topic-and-choice dialogue tables directly from Excel (<c>.xlsx</c>), <c>.csv</c>, or <c>.tsv</c> files
/// with zero third-party NuGet dependencies. Supports both the 12-column branching CSV schema
/// (<c>NodeID,NPC,TriggerState,Speaker,Line,Choice1,NextNode1,Choice2,NextNode2,Choice3,NextNode3,ActionTag</c>)
/// and extended topic/condition columns (<c>Topic,Faction,Priority,MinDisposition,Conditions,AddTopics,JournalId,JournalStage,JournalText</c>).
/// </summary>
public static class DialogueSpreadsheetLoader
{
    public static void LoadDirectoryInto(PrototypeManager proto, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(directoryPath) || !Directory.Exists(directoryPath)) return;

        var files = Directory.EnumerateFiles(directoryPath, "*.*", SearchOption.AllDirectories)
            .Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".tsv", StringComparison.OrdinalIgnoreCase)
                     || f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase);

        foreach (string file in files)
        {
            try
            {
                LoadFileInto(proto, file);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[DialogueSpreadsheetLoader] Failed to load '{file}': {ex.Message}");
            }
        }
    }

    public static void LoadFileInto(PrototypeManager proto, string filePath)
    {
        string ext = Path.GetExtension(filePath).ToLowerInvariant();
        string baseId = Path.GetFileNameWithoutExtension(filePath);

        if (ext == ".xlsx")
        {
            foreach (var (sheetName, rows) in ReadXlsxSheets(filePath))
            {
                RegisterSheet(proto, $"{baseId}_{sheetName}", sheetName, rows);
            }
        }
        else
        {
            char delimiter = ext == ".tsv" ? '\t' : ',';
            var rows = ParseDelimited(File.ReadAllText(filePath), delimiter);
            RegisterSheet(proto, baseId, baseId, rows);
        }
    }

    /// <summary>Parses raw CSV text into a <see cref="DialogueTablePrototype"/> (useful for tests and hot-reload).</summary>
    public static DialogueTablePrototype ParseCsvTable(string tableId, string csvContent, char delimiter = ',')
    {
        var rows = ParseDelimited(csvContent, delimiter);
        var (table, _) = ConvertRows(tableId, rows);
        return table;
    }

    private static void RegisterSheet(PrototypeManager proto, string tableId, string sheetName, List<List<string>> rows)
    {
        if (rows.Count < 2) return;

        // Detect dedicated Topics sheet (headers contain TopicId/ID + DisplayName, no Line column)
        var headers = rows[0].Select(h => NormalizeHeader(h)).ToList();
        bool hasLine = headers.Contains("line") || headers.Contains("text");
        bool isTopicSheet = !hasLine && (headers.Contains("displayname") || sheetName.Equals("Topics", StringComparison.OrdinalIgnoreCase));

        if (isTopicSheet)
        {
            foreach (var topic in ParseTopicsSheet(rows))
                proto.RegisterDataPrototype(topic);
            return;
        }

        var (table, discoveredTopics) = ConvertRows(tableId, rows);
        if (table.Entries.Count > 0)
            proto.RegisterDataPrototype(table);

        foreach (var topic in discoveredTopics)
        {
            if (proto.TryIndex<DialogueTopicPrototype>(topic.ID) == null)
                proto.RegisterDataPrototype(topic);
        }
    }

    private static List<DialogueTopicPrototype> ParseTopicsSheet(List<List<string>> rows)
    {
        var col = MapHeaders(rows[0]);
        var list = new List<DialogueTopicPrototype>();
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            string id = Get(row, col, "id", "topicid", "topic");
            string display = Get(row, col, "displayname", "name", "label");
            if (string.IsNullOrWhiteSpace(id) && string.IsNullOrWhiteSpace(display)) continue;
            if (string.IsNullOrWhiteSpace(id)) id = display;
            if (string.IsNullOrWhiteSpace(display)) display = id;

            var topic = new DialogueTopicPrototype
            {
                ID = id.Trim(),
                DisplayName = display.Trim(),
                StartingKnown = ParseBool(Get(row, col, "startingknown", "known", "start")),
                Category = Get(row, col, "category", "group") is { Length: > 0 } cat ? cat : "general"
            };
            string aliases = Get(row, col, "aliases", "keywords");
            if (!string.IsNullOrWhiteSpace(aliases))
            {
                foreach (var part in aliases.Split(new[] { ';', '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    topic.Aliases.Add(part);
            }
            list.Add(topic);
        }
        return list;
    }

    private static (DialogueTablePrototype Table, List<DialogueTopicPrototype> Topics) ConvertRows(string tableId, List<List<string>> rows)
    {
        var table = new DialogueTablePrototype { ID = tableId };
        var topics = new Dictionary<string, DialogueTopicPrototype>(StringComparer.OrdinalIgnoreCase);
        if (rows.Count < 2) return (table, new List<DialogueTopicPrototype>());

        var col = MapHeaders(rows[0]);
        for (int r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.All(string.IsNullOrWhiteSpace)) continue;

            string line = Get(row, col, "line", "text", "response");
            string nodeId = Get(row, col, "nodeid", "id");
            if (string.IsNullOrWhiteSpace(line) && string.IsNullOrWhiteSpace(nodeId)) continue;

            string topic = Get(row, col, "topic", "keyword");
            var entry = new DialogueEntry
            {
                NodeId = string.IsNullOrWhiteSpace(nodeId) ? $"{tableId}_R{r}" : nodeId.Trim(),
                Npc = Get(row, col, "npc", "npcid", "actor"),
                Faction = Get(row, col, "faction"),
                Topic = topic,
                TriggerState = Get(row, col, "triggerstate", "state"),
                Priority = ParseInt(Get(row, col, "priority")),
                MinDisposition = ParseInt(Get(row, col, "mindisposition", "disposition")),
                Conditions = Get(row, col, "conditions", "filter"),
                Speaker = Get(row, col, "speaker"),
                Line = line,
                ActionTag = Get(row, col, "actiontag", "action", "result") is { Length: > 0 } act ? act : "NONE",
                JournalId = Get(row, col, "journalid", "questid"),
                JournalStage = ParseInt(Get(row, col, "journalstage", "queststage")),
                JournalText = Get(row, col, "journaltext", "journal"),
                RowOrder = r
            };

            for (int c = 1; c <= 6; c++)
            {
                string choiceText = Get(row, col, $"choice{c}");
                string nextNode = Get(row, col, $"nextnode{c}", $"next{c}");
                if (!string.IsNullOrWhiteSpace(choiceText))
                {
                    entry.Choices.Add(new DialogueChoice
                    {
                        Text = choiceText,
                        NextNode = string.IsNullOrWhiteSpace(nextNode) ? "END" : nextNode.Trim()
                    });
                }
            }

            string addTopics = Get(row, col, "addtopics", "unlocktopics");
            if (!string.IsNullOrWhiteSpace(addTopics))
            {
                foreach (var t in addTopics.Split(new[] { ';', '|', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    entry.AddTopics.Add(t);
                    EnsureTopic(topics, t);
                }
            }

            if (!string.IsNullOrWhiteSpace(topic) &&
                !topic.Equals("Greeting", StringComparison.OrdinalIgnoreCase) &&
                !topic.Equals("Refusal", StringComparison.OrdinalIgnoreCase))
            {
                EnsureTopic(topics, topic);
            }

            table.Entries.Add(entry);
        }

        return (table, topics.Values.ToList());
    }

    private static void EnsureTopic(Dictionary<string, DialogueTopicPrototype> topics, string rawTopic)
    {
        string trimmed = rawTopic.Trim();
        if (trimmed.Length == 0 || topics.ContainsKey(trimmed)) return;
        topics[trimmed] = new DialogueTopicPrototype
        {
            ID = trimmed,
            DisplayName = trimmed
        };
    }

    /// <summary>RFC-4180 compliant CSV/TSV parser supporting quoted newlines, escaped quotes, and BOM.</summary>
    public static List<List<string>> ParseDelimited(string content, char delimiter = ',')
    {
        var rows = new List<List<string>>();
        if (string.IsNullOrEmpty(content)) return rows;

        int i = content[0] == '\uFEFF' ? 1 : 0;
        var currentRow = new List<string>();
        var field = new StringBuilder();
        bool inQuotes = false;

        while (i < content.Length)
        {
            char ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        field.Append('"');
                        i += 2;
                    }
                    else
                    {
                        inQuotes = false;
                        i++;
                    }
                }
                else
                {
                    field.Append(ch);
                    i++;
                }
            }
            else
            {
                if (ch == '"' && field.Length == 0)
                {
                    inQuotes = true;
                    i++;
                }
                else if (ch == delimiter)
                {
                    currentRow.Add(field.ToString().Trim());
                    field.Clear();
                    i++;
                }
                else if (ch == '\r' || ch == '\n')
                {
                    currentRow.Add(field.ToString().Trim());
                    field.Clear();
                    if (currentRow.Any(s => s.Length > 0))
                        rows.Add(currentRow);
                    currentRow = new List<string>();
                    if (ch == '\r' && i + 1 < content.Length && content[i + 1] == '\n') i += 2;
                    else i++;
                }
                else
                {
                    field.Append(ch);
                    i++;
                }
            }
        }

        if (field.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(field.ToString().Trim());
            if (currentRow.Any(s => s.Length > 0))
                rows.Add(currentRow);
        }

        return rows;
    }

    /// <summary>
    /// Reads all worksheets from an Excel <c>.xlsx</c> OpenXML zip file without any external library.
    /// </summary>
    public static List<(string SheetName, List<List<string>> Rows)> ReadXlsxSheets(string xlsxPath)
    {
        var result = new List<(string, List<List<string>>)>();
        using var zip = ZipFile.OpenRead(xlsxPath);

        // 1. Read shared strings table if present
        var sharedStrings = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry != null)
        {
            using var s = ssEntry.Open();
            var doc = XDocument.Load(s);
            XNamespace ns = doc.Root!.Name.Namespace;
            foreach (var si in doc.Root.Elements(ns + "si"))
            {
                var sb = new StringBuilder();
                foreach (var t in si.Descendants(ns + "t"))
                    sb.Append(t.Value);
                sharedStrings.Add(sb.ToString());
            }
        }

        // 2. Read workbook sheet names + relationships
        var sheetNames = new List<(string Name, string Path)>();
        var wbEntry = zip.GetEntry("xl/workbook.xml");
        var relsEntry = zip.GetEntry("xl/_rels/workbook.xml.rels");
        var relMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (relsEntry != null)
        {
            using var rs = relsEntry.Open();
            var rDoc = XDocument.Load(rs);
            foreach (var rel in rDoc.Root!.Elements())
            {
                string? id = rel.Attribute("Id")?.Value;
                string? target = rel.Attribute("Target")?.Value;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(target))
                    relMap[id] = target.TrimStart('/').StartsWith("xl/", StringComparison.OrdinalIgnoreCase)
                        ? target.TrimStart('/')
                        : "xl/" + target.TrimStart('/');
            }
        }

        if (wbEntry != null)
        {
            using var ws = wbEntry.Open();
            var wbDoc = XDocument.Load(ws);
            XNamespace ns = wbDoc.Root!.Name.Namespace;
            XNamespace rNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            foreach (var sheet in wbDoc.Descendants(ns + "sheet"))
            {
                string name = sheet.Attribute("name")?.Value ?? "Sheet1";
                string? rId = sheet.Attribute(rNs + "id")?.Value;
                if (rId != null && relMap.TryGetValue(rId, out string? target))
                    sheetNames.Add((name, target));
            }
        }

        if (sheetNames.Count == 0)
        {
            foreach (var entry in zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
                sheetNames.Add((Path.GetFileNameWithoutExtension(entry.Name), entry.FullName));
        }

        // 3. Parse each worksheet's rows and sparse cells (respecting column letter indices like A1, C1)
        foreach (var (name, path) in sheetNames)
        {
            var entry = zip.GetEntry(path);
            if (entry == null) continue;
            using var s = entry.Open();
            var doc = XDocument.Load(s);
            XNamespace ns = doc.Root!.Name.Namespace;

            var rows = new List<List<string>>();
            foreach (var rowEl in doc.Descendants(ns + "row"))
            {
                var cells = new List<string>();
                foreach (var cEl in rowEl.Elements(ns + "c"))
                {
                    string? cellRef = cEl.Attribute("r")?.Value;
                    int colIdx = cellRef != null ? ColumnIndexFromRef(cellRef) : cells.Count;
                    while (cells.Count <= colIdx) cells.Add(string.Empty);

                    string? cellType = cEl.Attribute("t")?.Value;
                    string val = string.Empty;
                    if (cellType == "s")
                    {
                        string? vText = cEl.Element(ns + "v")?.Value;
                        if (int.TryParse(vText, out int ssIdx) && ssIdx >= 0 && ssIdx < sharedStrings.Count)
                            val = sharedStrings[ssIdx];
                    }
                    else if (cellType == "inlineStr")
                    {
                        val = string.Concat(cEl.Descendants(ns + "t").Select(t => t.Value));
                    }
                    else
                    {
                        val = cEl.Element(ns + "v")?.Value ?? string.Empty;
                    }
                    cells[colIdx] = val.Trim();
                }

                if (cells.Any(x => x.Length > 0))
                    rows.Add(cells);
            }
            result.Add((name, rows));
        }

        return result;
    }

    private static int ColumnIndexFromRef(string cellRef)
    {
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (ch is >= 'A' and <= 'Z') col = col * 26 + (ch - 'A' + 1);
            else if (ch is >= 'a' and <= 'z') col = col * 26 + (ch - 'a' + 1);
            else break;
        }
        return Math.Max(0, col - 1);
    }

    private static Dictionary<string, int> MapHeaders(List<string> headerRow)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headerRow.Count; i++)
        {
            string norm = NormalizeHeader(headerRow[i]);
            if (norm.Length > 0 && !map.ContainsKey(norm))
                map[norm] = i;
        }
        return map;
    }

    private static string NormalizeHeader(string h) =>
        new string(h.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();

    private static string Get(List<string> row, Dictionary<string, int> col, params string[] names)
    {
        foreach (string n in names)
        {
            if (col.TryGetValue(n, out int idx) && idx >= 0 && idx < row.Count)
                return row[idx];
        }
        return string.Empty;
    }

    private static int ParseInt(string s) => int.TryParse(s, out int v) ? v : 0;

    private static bool ParseBool(string s) =>
        s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" || s.Equals("yes", StringComparison.OrdinalIgnoreCase);
}
