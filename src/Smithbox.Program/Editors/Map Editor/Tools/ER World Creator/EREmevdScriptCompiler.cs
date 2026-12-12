using SoulsFormats;
using StudioCore.Application;
using StudioCore.Editors.EmevdEditor;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record ERScriptDiagnostic(int Line, string Severity, string Message);

public sealed class EREmevdCompileResult
{
    public bool Success { get; set; }
    public EMEVD Emevd { get; set; }
    public List<ERScriptDiagnostic> Diagnostics { get; } = new();
    public int EventCount { get; set; }
    public int InstructionCount { get; set; }
    public string Summary { get; set; } = "";
}

/// <summary>
/// Milestone 4 (M4.1): DarkScript3-compatible JS/EMEDF EMEVD script compiler and decompiler
/// backed by Smithbox's ER EMEDF instruction catalog (Assets/EMEVD/Layouts/ER.json).
/// </summary>
public static class EREmevdScriptCompiler
{
    private static readonly Lazy<EmevdCatalog> CachedErCatalog = new(LoadDefaultErCatalog);

    private static readonly Dictionary<string, (int Bank, int Id)> FriendlyAliases =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["RegisterBonfire"] = (2009, 3),
            ["InitializeEvent"] = (2000, 0),
            ["InitializeCommonEvent"] = (2000, 6),
            ["SetEventFlag"] = (2003, 66),
            ["SetNetworkConnectedEventFlag"] = (2003, 69),
            ["EndIfEventFlag"] = (1003, 2),
            ["EndUnconditionally"] = (1000, 4),
            ["RestartUnconditionally"] = (1000, 4),
            ["WaitFixedTimeSeconds"] = (1001, 0),
            ["WaitForConditionGroupState"] = (1000, 0),
            ["WaitForConditionGroup"] = (1000, 0),
            ["SkipUnconditionally"] = (1000, 3),
            ["WarpPlayer"] = (2003, 14),
            ["AwardItemLot"] = (2003, 4),
            ["DisplayBossHealthBar"] = (2003, 11),
            ["HandleBossDefeatAndDisplayBanner"] = (2003, 12),
            ["SetBossBGM"] = (2010, 10),
            ["ChangeCharacterEnableState"] = (2004, 5),
            ["SetCharacterAIState"] = (2004, 1),
            ["SetCharacterGravity"] = (2004, 10),
            ["SetCharacterEventTarget"] = (2004, 11),
            ["SetCharacterImmortality"] = (2004, 12),
            ["SetEventPoint"] = (2004, 18),
            ["SetSpEffect"] = (2004, 8),
            ["ClearSpEffect"] = (2004, 21),
            ["ChangeCharacterCollisionState"] = (2004, 39),
            ["WarpCharacterAndSetFloor"] = (2004, 40),
            ["IssueShortWarpRequest"] = (2004, 41),
            ["WarpCharacterAndCopyFloor"] = (2004, 42),
            ["RequestCharacterAnimationReset"] = (2004, 43),
            ["SetCharacterDisableOnHitUnload"] = (2004, 69),
            ["SetCharacterFadeOnEnable"] = (2004, 73),
            ["ForceAnimationPlayback"] = (2003, 18),
            ["ChangeAssetEnableState"] = (2005, 3),
            ["RequestAssetDestruction"] = (2005, 1),
            ["ReproduceAssetAnimation"] = (2005, 7),
            ["SpawnOneshotSFX"] = (2006, 3),
            ["ChangeCamera"] = (2008, 1),
            ["SetCameraVibration"] = (2008, 2),
            ["PlaySE"] = (2010, 2),
            ["IfEventFlag"] = (3, 0),
            ["IfInOutsideArea"] = (3, 2),
            ["IfEntityWithinDistance"] = (3, 4),
            ["IfActionButtonInArea"] = (3, 24),
            ["IfCharacterDeadAlive"] = (4, 0)
        };

    private static readonly Regex ParamTokenRegex = new(@"^X(\d+)_(\d+)$", RegexOptions.Compiled);

    public static EmevdCatalog LoadDefaultErCatalog()
    {
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "Assets", "EMEVD", "Layouts", "ER.json"),
            Path.Combine(Directory.GetCurrentDirectory(), "Assets", "EMEVD", "Layouts", "ER.json"),
            Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Smithbox.Data", "Assets", "EMEVD", "Layouts", "ER.json"),
            @"e:\SmithboxEnhanced\src\Smithbox.Data\Assets\EMEVD\Layouts\ER.json"
        ];

        foreach (var path in candidates)
        {
            var full = Path.GetFullPath(path);
            if (File.Exists(full))
                return EmevdCatalog.Load(full);
        }

        return new EmevdCatalog { Game = "ER" };
    }

    public static EmevdCatalog GetCatalog(EmevdCatalog catalog = null) => catalog ?? CachedErCatalog.Value;

    public static string DecompileToScript(EMEVD emevd, EmevdCatalog catalog = null)
    {
        ArgumentNullException.ThrowIfNull(emevd);
        var cat = GetCatalog(catalog);
        var nameLookup = BuildReverseAliasMap(cat);

        var sb = new StringBuilder();
        sb.AppendLine("// Elden Ring EMEVD Script (DarkScript3-compatible EMEDF syntax)");
        sb.AppendLine($"// Events: {emevd.Events.Count}");
        sb.AppendLine();

        foreach (var ev in emevd.Events)
        {
            var rest = ev.RestBehavior.ToString();
            var script = EmevdScript.Build(cat, ev);
            var paramDecls = script.Slots.Count > 0
                ? string.Join(", ", script.Slots.Select(s => EmevdScript.SlotName(s.Source, s.Size)))
                : "";

            sb.AppendLine($"Event({ev.ID}, {rest}, function({paramDecls}) {{");

            for (int i = 0; i < script.Lines.Count; i++)
            {
                var line = script.Lines[i];
                var instr = line.Instr;
                if (nameLookup.TryGetValue((instr.Bank, instr.ID), out var fnName) && line.Decoded.Fits)
                {
                    var argsText = FormatDecodedArgs(line);
                    sb.AppendLine($"    {fnName}({argsText});");
                }
                else
                {
                    var hexBytes = instr.ArgData != null && instr.ArgData.Length > 0
                        ? "\"" + BitConverter.ToString(instr.ArgData).Replace("-", " ") + "\""
                        : "\"\"";
                    sb.AppendLine($"    Instr({instr.Bank}, {instr.ID}, {hexBytes});");
                }

                if (line.Params.Count > 0 && !(nameLookup.ContainsKey((instr.Bank, instr.ID)) && line.Decoded.Fits))
                {
                    foreach (var p in line.Params.Values)
                        sb.AppendLine($"    // Param binding: src=X{p.SourceStartByte}_{p.ByteCount} -> target={p.TargetStartByte}");
                }
            }

            sb.AppendLine("});");
            sb.AppendLine();
        }

        return sb.ToString();
    }

    public static EREmevdCompileResult CompileScript(string source, EmevdCatalog catalog = null)
    {
        var result = new EREmevdCompileResult();
        if (string.IsNullOrWhiteSpace(source))
        {
            result.Diagnostics.Add(new ERScriptDiagnostic(1, "Error", "Script source is empty."));
            return result;
        }

        var cat = GetCatalog(catalog);
        var funcMap = BuildForwardAliasMap(cat);
        var emevd = new EMEVD(ERWorldCreatorConstants.ErEmevdGame)
        {
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        var cleanChars = StripCommentsPreservingNewlines(source);
        int pos = 0;

        while (pos < cleanChars.Length)
        {
            SkipWhitespace(cleanChars, ref pos);
            if (pos >= cleanChars.Length)
                break;

            int lineNum = LineNumberAt(cleanChars, pos);
            if (!TryMatchKeyword(cleanChars, pos, "Event"))
            {
                int nextSemi = cleanChars.IndexOfAny([';', '\n'], pos);
                var snippet = (nextSemi >= 0 ? cleanChars[pos..nextSemi] : cleanChars[pos..]).Trim();
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Expected 'Event(id, behavior, function(...) {{ ... }});', found '{snippet}'."));
                break;
            }

            pos += "Event".Length;
            SkipWhitespace(cleanChars, ref pos);
            if (pos >= cleanChars.Length || cleanChars[pos] != '(')
            {
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", "Expected '(' after Event."));
                break;
            }

            if (!TryExtractBalanced(cleanChars, pos, '(', ')', out var headerText, out int afterHeader))
            {
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", "Unclosed '(' in Event(...) declaration."));
                break;
            }

            if (!TryParseEventHeader(headerText, out long eventId, out var restBehavior, out int bodyRelativeStart, out var headerErr))
            {
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", headerErr));
                pos = afterHeader;
                continue;
            }

            int braceOpenIndex = cleanChars.IndexOf('{', pos + 1 + bodyRelativeStart);
            if (braceOpenIndex < 0 || braceOpenIndex >= afterHeader)
            {
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Event {eventId} function body missing '{{'."));
                pos = afterHeader;
                continue;
            }

            if (!TryExtractBalanced(cleanChars, braceOpenIndex, '{', '}', out var bodyText, out int afterBrace))
            {
                result.Diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Event {eventId} has unclosed '{{' block."));
                break;
            }

            int bodyStartLine = LineNumberAt(cleanChars, braceOpenIndex);
            var ev = new EMEVD.Event(eventId, restBehavior);
            CompileEventBody(bodyText, bodyStartLine, ev, cat, funcMap, result.Diagnostics);
            emevd.Events.Add(ev);

            pos = afterHeader;
            SkipWhitespace(cleanChars, ref pos);
            if (pos < cleanChars.Length && cleanChars[pos] == ';')
                pos++;
        }

        bool hasErrors = result.Diagnostics.Any(d => d.Severity == "Error");
        if (!hasErrors && emevd.Events.Count == 0)
        {
            result.Diagnostics.Add(new ERScriptDiagnostic(1, "Error", "No Event(...) definitions found."));
            hasErrors = true;
        }

        result.Emevd = emevd;
        result.EventCount = emevd.Events.Count;
        result.InstructionCount = emevd.Events.Sum(e => e.Instructions.Count);
        result.Success = !hasErrors;
        result.Summary = result.Success
            ? $"Compiled {result.EventCount} events ({result.InstructionCount} instructions) with 0 errors."
            : $"Compile failed with {result.Diagnostics.Count(d => d.Severity == "Error")} error(s).";

        return result;
    }

    public static (bool Success, string Script, string Message) LoadMapEmevdScript(ProjectEntry project, string mapId)
    {
        if (project?.VFS?.FS == null || string.IsNullOrWhiteSpace(mapId))
            return (false, "", "No active project or map loaded.");

        var normMap = ERWorldCreatorConstants.NormalizeMapId(mapId);
        var vfsPath = ERWorldCreatorConstants.GetEmevdVfsPath(normMap);
        if (!project.VFS.FS.FileExists(vfsPath))
        {
            var graceIds = ERWorldCreatorConstants.DeriveGraceEntityIds(normMap);
            var starter = BuildStarterMapScript(normMap, graceIds.EventFlagId, graceIds.AssetEntityId);
            return (true, starter, $"No {vfsPath} found; loaded starter EMEVD template.");
        }

        var raw = project.VFS.FS.ReadFile(vfsPath);
        if (raw == null || raw.Value.Length == 0)
            return (false, "", $"Could not read {vfsPath}.");

        var emevd = EMEVD.Read(raw.Value.ToArray());
        var script = DecompileToScript(emevd);
        return (true, script, $"Loaded {emevd.Events.Count} events from {vfsPath}.");
    }

    public static EREmevdCompileResult CompileAndSaveMapEmevd(ProjectEntry project, string mapId, string source)
    {
        var result = CompileScript(source);
        if (!result.Success || result.Emevd == null)
            return result;

        if (project?.VFS?.ProjectFS == null || string.IsNullOrWhiteSpace(mapId))
        {
            result.Success = false;
            result.Diagnostics.Add(new ERScriptDiagnostic(1, "Error", "No active writable project loaded."));
            result.Summary = "No active writable project loaded.";
            return result;
        }

        var vfsPath = ERWorldCreatorConstants.GetEmevdVfsPath(ERWorldCreatorConstants.NormalizeMapId(mapId));
        var relPath = ERWorldCreatorConstants.ToProjectRelativePath(vfsPath);
        result.Emevd.Compression = ERWorldCreatorConstants.ErDcxType;
        project.VFS.ProjectFS.WriteFile(relPath, result.Emevd.Write());
        result.Summary = $"Compiled & saved {result.EventCount} events ({result.InstructionCount} instructions) -> {vfsPath}";
        return result;
    }

    public static string BuildStarterMapScript(string mapId, uint graceFlagId, uint graceAssetEntityId)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"// Event script for {mapId}");
        sb.AppendLine("Event(0, Default, function() {");
        sb.AppendLine($"    RegisterBonfire({graceFlagId}, {graceAssetEntityId}, 0, 0, 0, 5);");
        sb.AppendLine("});");
        return sb.ToString();
    }

    private static void CompileEventBody(
        string body,
        int baseLine,
        EMEVD.Event ev,
        EmevdCatalog catalog,
        Dictionary<string, (int Bank, int Id)> funcMap,
        List<ERScriptDiagnostic> diagnostics)
    {
        var statements = SplitTopLevelStatements(body, baseLine);
        foreach (var (stmt, stmtLine) in statements)
        {
            if (string.IsNullOrWhiteSpace(stmt))
                continue;

            var openIdx = stmt.IndexOf('(');
            var closeIdx = stmt.LastIndexOf(')');
            if (openIdx <= 0 || closeIdx < openIdx)
            {
                diagnostics.Add(new ERScriptDiagnostic(stmtLine, "Error", $"Invalid statement syntax '{stmt}'. Expected 'InstructionName(arg0, ...);'."));
                continue;
            }

            var funcName = stmt[..openIdx].Trim();
            var argsRaw = stmt[(openIdx + 1)..closeIdx];
            var argTokens = SplitArgs(argsRaw);

            if (string.Equals(funcName, "Instr", StringComparison.OrdinalIgnoreCase))
            {
                if (argTokens.Count < 2
                    || !int.TryParse(argTokens[0], out int bank)
                    || !int.TryParse(argTokens[1], out int id))
                {
                    diagnostics.Add(new ERScriptDiagnostic(stmtLine, "Error", "Instr(bank, id, \"hex\") requires numeric bank and id."));
                    continue;
                }

                byte[] argBytes = Array.Empty<byte>();
                if (argTokens.Count >= 3)
                {
                    var hexStr = argTokens[2].Trim().Trim('"').Trim('\'');
                    if (!TryParseHexBytes(hexStr, out argBytes))
                    {
                        diagnostics.Add(new ERScriptDiagnostic(stmtLine, "Error", $"Invalid hex string '{argTokens[2]}' in Instr()."));
                        continue;
                    }
                }

                ev.Instructions.Add(new EMEVD.Instruction(bank, id, argBytes));
                continue;
            }

            var normName = NormalizeIdentifier(funcName);
            if (!funcMap.TryGetValue(normName, out var key))
            {
                diagnostics.Add(new ERScriptDiagnostic(stmtLine, "Error", $"Unknown EMEVD instruction '{funcName}'."));
                continue;
            }

            var def = catalog.Find(key.Bank, key.Id);
            if (def == null)
            {
                diagnostics.Add(new ERScriptDiagnostic(stmtLine, "Error", $"Catalog missing layout for {key.Bank}[{key.Id:D2}]."));
                continue;
            }

            int instrIndex = ev.Instructions.Count;
            if (!TryEncodeCallArgs(def, argTokens, instrIndex, stmtLine, out byte[] encodedArgs, out var bindings, diagnostics))
                continue;

            ev.Instructions.Add(new EMEVD.Instruction(key.Bank, key.Id, encodedArgs));
            ev.Parameters.AddRange(bindings);
        }
    }

    private static bool TryEncodeCallArgs(
        EmevdInstrDef def,
        List<string> argTokens,
        int instrIndex,
        int lineNum,
        out byte[] encodedArgs,
        out List<EMEVD.Parameter> bindings,
        List<ERScriptDiagnostic> diagnostics)
    {
        encodedArgs = Array.Empty<byte>();
        bindings = new List<EMEVD.Parameter>();

        int requiredCount = def.Args.TakeWhile(a => !a.Optional).Count();
        if (def.RepeatLastArg && def.Args.Count > 0 && def.Args[^1].Optional == false)
        {
            requiredCount = Math.Max(0, def.Args.Count - 1);
        }

        if (argTokens.Count < requiredCount)
        {
            diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"{def.DisplayName} expects at least {requiredCount} argument(s), got {argTokens.Count}."));
            return false;
        }

        if (!def.RepeatLastArg && argTokens.Count > def.Args.Count)
        {
            diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"{def.DisplayName} accepts at most {def.Args.Count} argument(s), got {argTokens.Count}."));
            return false;
        }

        var argTypes = new List<EmevdArgType>(Math.Max(argTokens.Count, def.Args.Count));
        for (int i = 0; i < argTokens.Count; i++)
        {
            var argDef = i < def.Args.Count ? def.Args[i] : def.Args[^1];
            argTypes.Add(argDef.Type);
        }

        // Pad omitted trailing argument(s) (e.g. 2-arg InitializeEvent(0, id) -> 12-byte 3-arg instruction)
        if (def.RepeatLastArg && argTypes.Count < def.Args.Count)
        {
            for (int i = argTypes.Count; i < def.Args.Count; i++)
                argTypes.Add(def.Args[i].Type);
        }

        if (argTypes.Count == 0)
            return true;

        var (offsets, totalSize) = EmevdDecoded.Offsets(argTypes);
        if (def.Lengths.Count > 0)
        {
            int minLen = def.Lengths.Min();
            if (totalSize < minLen)
                totalSize = minLen;
        }
        encodedArgs = new byte[totalSize];

        for (int i = 0; i < argTokens.Count; i++)
        {
            var tok = argTokens[i].Trim();
            var type = argTypes[i];
            int offset = offsets[i];

            var pm = ParamTokenRegex.Match(tok);
            if (pm.Success)
            {
                long srcStart = long.Parse(pm.Groups[1].Value, CultureInfo.InvariantCulture);
                int byteCount = int.Parse(pm.Groups[2].Value, CultureInfo.InvariantCulture);
                bindings.Add(new EMEVD.Parameter(instrIndex, offset, srcStart, byteCount));
                continue;
            }

            if (type == EmevdArgType.F32)
            {
                if (!float.TryParse(tok, NumberStyles.Float, CultureInfo.InvariantCulture, out float fv))
                {
                    diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Argument {i + 1} ('{tok}') must be a float for {def.DisplayName}."));
                    return false;
                }
                Buffer.BlockCopy(EmevdDecoded.EncodeFloat(fv), 0, encodedArgs, offset, 4);
            }
            else
            {
                if (!TryParseIntegerLiteral(tok, out long iv) || !EmevdDecoded.EncodeInt(type, iv, out var bytes))
                {
                    diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Argument {i + 1} ('{tok}') invalid or out of range for {EmevdDecoded.TypeName(type)} in {def.DisplayName}."));
                    return false;
                }
                Buffer.BlockCopy(bytes, 0, encodedArgs, offset, bytes.Length);
            }
        }

        return true;
    }

    private static Dictionary<(int Bank, int Id), string> BuildReverseAliasMap(EmevdCatalog cat)
    {
        var map = new Dictionary<(int Bank, int Id), string>();
        foreach (var kv in FriendlyAliases)
            map.TryAdd(kv.Value, kv.Key);

        foreach (var cls in cat.Classes.Values)
        {
            foreach (var ins in cls.Instructions.Values)
            {
                if (!map.ContainsKey((cls.Bank, ins.ID)) && ins.HasName)
                {
                    var sanitized = SanitizeToIdentifier(ins.Name);
                    if (!string.IsNullOrEmpty(sanitized))
                        map[(cls.Bank, ins.ID)] = sanitized;
                }
            }
        }

        return map;
    }

    private static Dictionary<string, (int Bank, int Id)> BuildForwardAliasMap(EmevdCatalog cat)
    {
        var map = new Dictionary<string, (int Bank, int Id)>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in FriendlyAliases)
            map[NormalizeIdentifier(kv.Key)] = kv.Value;

        foreach (var cls in cat.Classes.Values)
        {
            foreach (var ins in cls.Instructions.Values)
            {
                if (ins.HasName)
                {
                    var norm = NormalizeIdentifier(ins.Name);
                    if (!string.IsNullOrEmpty(norm))
                        map.TryAdd(norm, (cls.Bank, ins.ID));
                }
                map.TryAdd(NormalizeIdentifier($"Bank{cls.Bank}_{ins.ID}"), (cls.Bank, ins.ID));
            }
        }

        return map;
    }

    private static string FormatDecodedArgs(EmevdLine line)
    {
        var parts = new List<string>(line.Decoded.Args.Count);
        foreach (var arg in line.Decoded.Args)
        {
            if (line.Params.TryGetValue(arg.Offset, out var p))
            {
                parts.Add(EmevdScript.SlotName(p.SourceStartByte, p.ByteCount));
            }
            else if (arg.IsFloat)
            {
                parts.Add(arg.Float.ToString("0.####", CultureInfo.InvariantCulture));
            }
            else
            {
                parts.Add(arg.Int.ToString(CultureInfo.InvariantCulture));
            }
        }
        return string.Join(", ", parts);
    }

    private static string NormalizeIdentifier(string s) =>
        new((s ?? "").Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string SanitizeToIdentifier(string name)
    {
        var sb = new StringBuilder();
        bool upperNext = true;
        foreach (char c in name ?? "")
        {
            if (char.IsLetterOrDigit(c))
            {
                sb.Append(upperNext ? char.ToUpperInvariant(c) : c);
                upperNext = false;
            }
            else
            {
                upperNext = true;
            }
        }
        var res = sb.ToString();
        return res.Length > 0 && char.IsDigit(res[0]) ? "_" + res : res;
    }

    private static string StripCommentsPreservingNewlines(string source)
    {
        var sb = new StringBuilder(source.Length);
        bool inStr = false;
        char strChar = '\0';

        for (int i = 0; i < source.Length; i++)
        {
            char c = source[i];
            if (inStr)
            {
                sb.Append(c);
                if (c == '\\' && i + 1 < source.Length)
                {
                    sb.Append(source[++i]);
                }
                else if (c == strChar)
                {
                    inStr = false;
                }
                continue;
            }

            if (c == '"' || c == '\'')
            {
                inStr = true;
                strChar = c;
                sb.Append(c);
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                i += 2;
                while (i < source.Length && source[i] != '\n')
                    i++;
                if (i < source.Length)
                    sb.Append('\n');
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i + 1 < source.Length && !(source[i] == '*' && source[i + 1] == '/'))
                {
                    if (source[i] == '\n')
                        sb.Append('\n');
                    i++;
                }
                i++;
                continue;
            }

            sb.Append(c);
        }

        return sb.ToString();
    }

    private static bool TryExtractBalanced(string text, int openIndex, char openChar, char closeChar, out string inner, out int afterClose)
    {
        inner = "";
        afterClose = openIndex;
        int depth = 0;
        bool inStr = false;
        char strChar = '\0';

        for (int i = openIndex; i < text.Length; i++)
        {
            char c = text[i];
            if (inStr)
            {
                if (c == '\\' && i + 1 < text.Length) { i++; continue; }
                if (c == strChar) inStr = false;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                inStr = true;
                strChar = c;
                continue;
            }

            if (c == openChar) depth++;
            else if (c == closeChar)
            {
                depth--;
                if (depth == 0)
                {
                    inner = text[(openIndex + 1)..i];
                    afterClose = i + 1;
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryParseEventHeader(
        string headerText,
        out long eventId,
        out EMEVD.Event.RestBehaviorType behavior,
        out int braceSearchStart,
        out string error)
    {
        eventId = 0;
        behavior = EMEVD.Event.RestBehaviorType.Default;
        braceSearchStart = 0;
        error = null;

        int firstComma = headerText.IndexOf(',');
        int secondComma = firstComma >= 0 ? headerText.IndexOf(',', firstComma + 1) : -1;
        if (firstComma < 0 || secondComma < 0)
        {
            error = "Event(...) must have 3 arguments: Event(id, Default|Restart|End, function(...) { ... }).";
            return false;
        }

        var idStr = headerText[..firstComma].Trim();
        var restStr = headerText[(firstComma + 1)..secondComma].Trim();
        braceSearchStart = secondComma + 1;

        if (!TryParseIntegerLiteral(idStr, out eventId))
        {
            error = $"Invalid Event ID '{idStr}'.";
            return false;
        }

        if (!Enum.TryParse<EMEVD.Event.RestBehaviorType>(restStr, ignoreCase: true, out behavior))
        {
            error = $"Invalid RestBehavior '{restStr}'. Expected Default, Restart, or End.";
            return false;
        }

        return true;
    }

    private static List<(string Statement, int Line)> SplitTopLevelStatements(string body, int baseLine)
    {
        var list = new List<(string, int)>();
        int start = 0;
        int line = baseLine;
        int startLine = baseLine;
        bool seenContent = false;
        bool inStr = false;
        char strChar = '\0';

        for (int i = 0; i < body.Length; i++)
        {
            char c = body[i];
            if (c == '\n')
            {
                line++;
                continue;
            }

            if (!seenContent && !char.IsWhiteSpace(c))
            {
                startLine = line;
                seenContent = true;
            }

            if (inStr)
            {
                if (c == '\\' && i + 1 < body.Length) { i++; continue; }
                if (c == strChar) inStr = false;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                inStr = true;
                strChar = c;
                continue;
            }

            if (c == ';')
            {
                var piece = body[start..i].Trim();
                if (!string.IsNullOrEmpty(piece))
                    list.Add((piece, startLine));
                start = i + 1;
                startLine = line;
                seenContent = false;
            }
        }

        var tail = body[start..].Trim();
        if (!string.IsNullOrEmpty(tail))
            list.Add((tail, startLine));

        return list;
    }

    private static List<string> SplitArgs(string argsRaw)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(argsRaw))
            return result;

        int start = 0;
        int depth = 0;
        bool inStr = false;
        char strChar = '\0';

        for (int i = 0; i < argsRaw.Length; i++)
        {
            char c = argsRaw[i];
            if (inStr)
            {
                if (c == '\\' && i + 1 < argsRaw.Length) { i++; continue; }
                if (c == strChar) inStr = false;
                continue;
            }

            if (c == '"' || c == '\'')
            {
                inStr = true;
                strChar = c;
                continue;
            }

            if (c == '(') depth++;
            else if (c == ')') depth--;
            else if (c == ',' && depth == 0)
            {
                result.Add(argsRaw[start..i].Trim());
                start = i + 1;
            }
        }

        result.Add(argsRaw[start..].Trim());
        return result;
    }

    private static bool TryParseIntegerLiteral(string tok, out long value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(tok))
            return false;

        if (tok.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return long.TryParse(tok[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);

        return long.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    private static bool TryParseHexBytes(string hex, out byte[] bytes)
    {
        bytes = Array.Empty<byte>();
        var cleaned = new string(hex.Where(c => !char.IsWhiteSpace(c)).ToArray());
        if (cleaned.Length == 0)
            return true;
        if (cleaned.Length % 2 != 0)
            return false;

        try
        {
            bytes = Convert.FromHexString(cleaned);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void SkipWhitespace(string text, ref int pos)
    {
        while (pos < text.Length && char.IsWhiteSpace(text[pos]))
            pos++;
    }

    private static bool TryMatchKeyword(string text, int pos, string keyword)
    {
        if (pos + keyword.Length > text.Length)
            return false;
        return text.AsSpan(pos, keyword.Length).SequenceEqual(keyword.AsSpan());
    }

    private static int LineNumberAt(string text, int index)
    {
        int line = 1;
        int limit = Math.Min(index, text.Length);
        for (int i = 0; i < limit; i++)
        {
            if (text[i] == '\n')
                line++;
        }
        return line;
    }
}
