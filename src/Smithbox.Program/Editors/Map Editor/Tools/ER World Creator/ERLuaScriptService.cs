using SoulsFormats;
using StudioCore.Application;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record ERLuaEntry(
    string BinderVfsPath,
    int FileId,
    string InnerPath,
    string FileName,
    string Source,
    bool WasBytecode = false,
    string FormatDescription = "Plain Lua source",
    string Disassembly = "");

/// <summary>
/// Milestone 4 (M4.1): Elden Ring Lua AI script (.lua inside .luabnd.dcx) reader, lightweight syntax
/// validator (balanced blocks, strings, delimiters with line diagnostics), and BND4 repacker.
/// </summary>
public static class ERLuaScriptService
{
    private static readonly Regex WordTokenRegex = new(@"\b[A-Za-z_][A-Za-z0-9_]*\b", RegexOptions.Compiled);

    public static List<ERScriptDiagnostic> ValidateLuaSyntax(string source)
    {
        var diagnostics = new List<ERScriptDiagnostic>();
        if (string.IsNullOrWhiteSpace(source))
        {
            diagnostics.Add(new ERScriptDiagnostic(1, "Error", "Lua script source is empty."));
            return diagnostics;
        }

        var blockStack = new Stack<(string Keyword, int Line)>();
        var parenStack = new Stack<(char Open, int Line)>();
        var lines = source.Replace("\r\n", "\n").Split('\n');
        bool inBlockComment = false;

        for (int lineIdx = 0; lineIdx < lines.Length; lineIdx++)
        {
            int lineNum = lineIdx + 1;
            var line = lines[lineIdx];
            var codeOnly = new StringBuilder(line.Length);

            bool inString = false;
            char stringQuote = '\0';

            for (int i = 0; i < line.Length; i++)
            {
                char c = line[i];

                if (inBlockComment)
                {
                    if (c == ']' && i + 1 < line.Length && line[i + 1] == ']')
                    {
                        inBlockComment = false;
                        i++;
                    }
                    continue;
                }

                if (inString)
                {
                    if (c == '\\' && i + 1 < line.Length)
                    {
                        i++;
                        continue;
                    }
                    if (c == stringQuote)
                        inString = false;
                    continue;
                }

                if (c == '-' && i + 1 < line.Length && line[i + 1] == '-')
                {
                    if (i + 3 < line.Length && line[i + 2] == '[' && line[i + 3] == '[')
                    {
                        inBlockComment = true;
                        i += 3;
                        continue;
                    }
                    break;
                }

                if (c == '"' || c == '\'')
                {
                    inString = true;
                    stringQuote = c;
                    codeOnly.Append(' ');
                    continue;
                }

                if (c is '(' or '[' or '{')
                    parenStack.Push((c, lineNum));
                else if (c is ')' or ']' or '}')
                {
                    char expectedOpen = c == ')' ? '(' : c == ']' ? '[' : '{';
                    if (parenStack.Count == 0 || parenStack.Peek().Open != expectedOpen)
                        diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Unexpected closing '{c}'."));
                    else
                        parenStack.Pop();
                }

                codeOnly.Append(c);
            }

            if (inString)
            {
                diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Unterminated string literal ({stringQuote})."));
            }

            foreach (Match m in WordTokenRegex.Matches(codeOnly.ToString()))
            {
                switch (m.Value)
                {
                    case "function":
                    case "if":
                    case "for":
                    case "while":
                    case "repeat":
                        blockStack.Push((m.Value, lineNum));
                        break;

                    case "until":
                        if (blockStack.Count == 0 || blockStack.Peek().Keyword != "repeat")
                            diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", "'until' without matching 'repeat'."));
                        else
                            blockStack.Pop();
                        break;

                    case "end":
                        if (blockStack.Count == 0)
                            diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", "Unexpected 'end' with no open block."));
                        else if (blockStack.Peek().Keyword == "repeat")
                            diagnostics.Add(new ERScriptDiagnostic(lineNum, "Error", $"Expected 'until' to close 'repeat' opened at line {blockStack.Peek().Line}."));
                        else
                            blockStack.Pop();
                        break;
                }
            }
        }

        while (blockStack.Count > 0)
        {
            var (kw, ln) = blockStack.Pop();
            diagnostics.Add(new ERScriptDiagnostic(ln, "Error", $"Unclosed Lua '{kw}' block."));
        }

        while (parenStack.Count > 0)
        {
            var (op, ln) = parenStack.Pop();
            diagnostics.Add(new ERScriptDiagnostic(ln, "Error", $"Unclosed '{op}' delimiter."));
        }

        return diagnostics;
    }

    public static List<ERLuaEntry> ListLuaScriptsInBinder(byte[] bndBytes, string binderVfsPath)
    {
        var entries = new List<ERLuaEntry>();
        if (bndBytes == null || bndBytes.Length == 0)
            return entries;

        using var bnd = BND4.Read(bndBytes);
        foreach (var f in bnd.Files)
        {
            if (!f.Name.EndsWith(".lua", StringComparison.OrdinalIgnoreCase))
                continue;

            var decoded = ERLua50Decompiler.Decode(f.Bytes.Span);
            entries.Add(new ERLuaEntry(
                binderVfsPath ?? "",
                f.ID,
                f.Name,
                Path.GetFileName(f.Name.Replace('\\', '/')),
                decoded.Source,
                decoded.WasBytecode,
                decoded.FormatDescription,
                decoded.Disassembly));
        }

        return entries;
    }

    public static byte[] UpsertLuaScriptInBinder(byte[] existingBndBytes, string innerNameOrPath, string luaSource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(innerNameOrPath);
        var encoded = Encoding.UTF8.GetBytes(luaSource ?? "");

        BND4 bnd;
        if (existingBndBytes != null && existingBndBytes.Length > 0)
        {
            bnd = BND4.Read(existingBndBytes);
            bnd.Compression = ERWorldCreatorConstants.ErDcxType;
        }
        else
        {
            bnd = new BND4
            {
                Version = ERWorldCreatorConstants.ErBinderVersion,
                Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
                Unicode = true,
                Extended = 4,
                Compression = ERWorldCreatorConstants.ErDcxType
            };
        }

        var existing = bnd.Files.FirstOrDefault(f =>
            string.Equals(f.Name, innerNameOrPath, StringComparison.OrdinalIgnoreCase)
            || string.Equals(Path.GetFileName(f.Name.Replace('\\', '/')), Path.GetFileName(innerNameOrPath.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase));

        if (existing != null)
        {
            existing.Bytes = encoded;
        }
        else
        {
            int nextId = bnd.Files.Count == 0 ? 1000 : bnd.Files.Max(f => f.ID) + 1;
            var fileName = innerNameOrPath.Contains('\\') || innerNameOrPath.Contains('/')
                ? innerNameOrPath
                : $@"N:\GR\data\INTERROOT_win64\script\ai\out\bin\{innerNameOrPath}";

            bnd.Files.Add(new BinderFile(Binder.FileFlags.Flag1, nextId, fileName, encoded)
            {
                CompressionType = DCX.Type.None
            });
        }

        using (bnd)
        {
            return bnd.Write();
        }
    }

    public static List<ERLuaEntry> LoadProjectLuaBinder(ProjectEntry project, string vfsPath)
    {
        if (project?.VFS?.FS == null || string.IsNullOrWhiteSpace(vfsPath) || !project.VFS.FS.FileExists(vfsPath))
            return new List<ERLuaEntry>();

        var raw = project.VFS.FS.ReadFile(vfsPath);
        if (raw == null || raw.Value.Length == 0)
            return new List<ERLuaEntry>();

        return ListLuaScriptsInBinder(raw.Value.ToArray(), vfsPath);
    }

    public static (bool Success, List<ERScriptDiagnostic> Diagnostics, string Message) SaveLuaScriptToProject(
        ProjectEntry project,
        string binderVfsPath,
        string innerLuaName,
        string source)
    {
        var diags = ValidateLuaSyntax(source);
        if (diags.Any(d => d.Severity == "Error"))
            return (false, diags, $"Lua syntax check failed with {diags.Count(d => d.Severity == "Error")} error(s).");

        if (project?.VFS?.ProjectFS == null || string.IsNullOrWhiteSpace(binderVfsPath))
            return (false, diags, "No active writable project or binder VFS path specified.");

        byte[] existing = null;
        if (project.VFS.ProjectFS.FileExists(binderVfsPath))
            existing = project.VFS.ProjectFS.ReadFile(binderVfsPath)?.ToArray();
        else if (project.VFS.FS.FileExists(binderVfsPath))
            existing = project.VFS.FS.ReadFile(binderVfsPath)?.ToArray();

        var packed = UpsertLuaScriptInBinder(existing, innerLuaName, source);
        project.VFS.ProjectFS.WriteFile(ERWorldCreatorConstants.ToProjectRelativePath(binderVfsPath), packed);
        return (true, diags, $"Validated & saved {innerLuaName} into {binderVfsPath}.");
    }

    public static string BuildStarterGoalScript(string goalName = "CustomGoal_Battle")
        => BuildErBattleGoalScript(0, goalName, null, 4.0f);

    public static string BuildErBattleGoalScript(
        int battleGoalId,
        string goalName = "CustomGoal_Battle",
        IReadOnlyList<int> attackAnimIds = null,
        float meleeRange = 4.0f)
    {
        var safeGoal = string.IsNullOrWhiteSpace(goalName) ? "CustomGoal_Battle" : goalName.Trim();
        var regToken = battleGoalId > 0 ? battleGoalId.ToString() : safeGoal;
        var safeMelee = Math.Clamp(meleeRange, 2.5f, 10.0f);
        var approachDist = MathF.Max(1.8f, safeMelee * 0.75f);

        var filteredAttacks = (attackAnimIds ?? Array.Empty<int>())
            .Where(id => id >= 3000 && id <= 3030)
            .Distinct()
            .OrderBy(id => id)
            .Take(8)
            .ToList();
        if (attackAnimIds == null)
            filteredAttacks.AddRange([3000, 3001, 3002]);

        var sb = new StringBuilder();
        sb.AppendLine($"-- Elden Ring Lua 5.0 AI Battle Goal ({safeGoal})");
        sb.AppendLine($"RegisterTableGoal({regToken}, \"{safeGoal}\")");
        sb.AppendLine($"REGISTER_GOAL_NO_SUB_GOAL({regToken}, true)");
        sb.AppendLine();
        sb.AppendLine("Goal.Initialize = function(arg0, arg1, arg2, arg3)");
        sb.AppendLine("end");
        sb.AppendLine();
        sb.AppendLine("Goal.Activate = function(arg0, arg1, goal)");
        sb.AppendLine("    Init_Pseudo_Global(arg1, goal)");
        sb.AppendLine("    local targetDist = arg1:GetDist(TARGET_ENE_0)");
        sb.AppendLine(FormattableString.Invariant($"    local meleeRange = {safeMelee:F2}"));
        sb.AppendLine(FormattableString.Invariant($"    local approachDist = {approachDist:F2}"));
        sb.AppendLine($"    if arg1:IsInsideTarget(TARGET_ENE_0, AI_DIR_TYPE_B, 120) and targetDist <= (meleeRange * 1.35) then");
        sb.AppendLine("        goal:AddSubGoal(GOAL_COMMON_Turn, 2.0, TARGET_ENE_0, 45)");
        if (filteredAttacks.Count > 0)
        {
            sb.AppendLine("    elseif targetDist <= meleeRange then");
            if (filteredAttacks.Count == 1)
            {
                sb.AppendLine($"        local atkId = {filteredAttacks[0]}");
            }
            else
            {
                sb.AppendLine("        local atkList = { " + string.Join(", ", filteredAttacks) + " }");
                sb.AppendLine($"        local atkIdx = arg1:GetRandam_Int(1, {filteredAttacks.Count})");
                sb.AppendLine("        local atkId = atkList[atkIdx]");
            }
            sb.AppendLine("        goal:AddSubGoal(GOAL_COMMON_AttackTunableSpin, 10.0, atkId, TARGET_ENE_0, 999, 1.5, 90, 0, 0)");
            sb.AppendLine("        local paceRoll = arg1:GetRandam_Int(1, 100)");
            sb.AppendLine("        if paceRoll <= 35 then");
            sb.AppendLine("            local sideDir = arg1:GetRandam_Int(0, 1)");
            sb.AppendLine("            goal:AddSubGoal(GOAL_COMMON_SidewayMove, 1.5, TARGET_ENE_0, sideDir, arg1:GetRandam_Int(30, 45), true, true, -1)");
            sb.AppendLine("        else");
            sb.AppendLine("            goal:AddSubGoal(GOAL_COMMON_Wait, 0.5, TARGET_ENE_0, 0, 0, 0)");
            sb.AppendLine("        end");
        }
        sb.AppendLine("    else");
        sb.AppendLine("        goal:AddSubGoal(GOAL_COMMON_ApproachTarget, 5.0, TARGET_ENE_0, approachDist, TARGET_SELF, false, -1)");
        sb.AppendLine("    end");
        sb.AppendLine("end");
        sb.AppendLine();
        sb.AppendLine("Goal.Update = function(arg0, arg1, goal)");
        sb.AppendLine("    return Update_Default_NoSubGoal(arg0, arg1, goal)");
        sb.AppendLine("end");
        sb.AppendLine();
        sb.AppendLine("Goal.Terminate = function(arg0, arg1, goal)");
        sb.AppendLine("end");
        return sb.ToString();
    }

    public static byte[] BuildErBattleLuaBnd(int battleGoalId, string luaSource)
    {
        if (battleGoalId <= 0)
            throw new ArgumentOutOfRangeException(nameof(battleGoalId), "Battle Goal ID must be positive.");

        var goalPrefix = $"{battleGoalId:D6}_battle";
        var encodedLua = Encoding.UTF8.GetBytes(luaSource ?? "");
        var gnlBytes = new LUAGNL { BigEndian = false, LongFormat = true }.Write();

        using var bnd = new BND4
        {
            Version = ERWorldCreatorConstants.ErBinderVersion,
            Format = Binder.Format.IDs | Binder.Format.Names1 | Binder.Format.Names2 | Binder.Format.Compression,
            Unicode = true,
            Extended = 4,
            Compression = ERWorldCreatorConstants.ErDcxType
        };

        bnd.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            1000,
            $@"N:\GR\data\INTERROOT_win64\script\ai\out\each\{goalPrefix}\{goalPrefix}.lua",
            encodedLua)
        {
            CompressionType = DCX.Type.None
        });

        bnd.Files.Add(new BinderFile(
            Binder.FileFlags.Flag1,
            1000000,
            $@"N:\GR\data\INTERROOT_win64\script\ai\out\each\{goalPrefix}\{goalPrefix}.luagnl",
            gnlBytes)
        {
            CompressionType = DCX.Type.None
        });

        return bnd.Write();
    }
}
