using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace StudioCore.Editors.MapEditor.ERWorldCreator;

public sealed record ERLuaDecodeResult(
    string Source,
    bool WasBytecode,
    string FormatDescription,
    string Disassembly);

/// <summary>
/// Lua 5.0 bytecode decoder, disassembler, and structured Lua source decompiler for FromSoftware
/// .luabnd.dcx AI scripts (Elden Ring, Dark Souls 3, Nightreign).
/// </summary>
public static class ERLua50Decompiler
{
    private const int Lua50MaxStack = 250; // RK(x): x < 250 => R[x], x >= 250 => K[x - 250]

    private static readonly Encoding ShiftJisEncoding;

    static ERLua50Decompiler()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        ShiftJisEncoding = Encoding.GetEncoding(932);
    }

    private enum Lua50OpCode
    {
        Move = 0,
        LoadK = 1,
        LoadBool = 2,
        LoadNil = 3,
        GetUpval = 4,
        GetGlobal = 5,
        GetTable = 6,
        SetGlobal = 7,
        SetUpval = 8,
        SetTable = 9,
        NewTable = 10,
        Self = 11,
        Add = 12,
        Sub = 13,
        Mul = 14,
        Div = 15,
        Pow = 16,
        Unm = 17,
        Not = 18,
        Concat = 19,
        Jmp = 20,
        Eq = 21,
        Lt = 22,
        Le = 23,
        Test = 24,
        Call = 25,
        TailCall = 26,
        Return = 27,
        ForLoop = 28,
        TForLoop = 29,
        TForPrep = 30,
        SetList = 31,
        SetListO = 32,
        Close = 33,
        Closure = 34
    }

    private sealed class LuaHeader
    {
        public byte Version;
        public bool LittleEndian;
        public int IntSize;
        public int SizeTSize;
        public int InstrSize;
        public int SizeOp;
        public int SizeA;
        public int SizeB;
        public int SizeC;
        public int NumberSize;
        public int PosOp;
        public int PosC;
        public int PosB;
        public int PosBx;
        public int PosA;
        public int MaxArgBx;
        public int MaxArgSBx;
    }

    private sealed class LuaConstant
    {
        public byte Tag; // 0=Nil, 1=Bool, 3=Number, 4=String
        public bool BoolVal;
        public double NumVal;
        public string StrVal = "";

        public string ToLuaLiteral() => Tag switch
        {
            0 => "nil",
            1 => BoolVal ? "true" : "false",
            3 => FormatLuaNumber(NumVal),
            4 => QuoteLuaString(StrVal),
            _ => "nil"
        };
    }

    private sealed record LuaLocalVar(string Name, int StartPc, int EndPc);

    private sealed class LuaProto
    {
        public string SourceName = "";
        public int LineDefined;
        public byte Nups;
        public byte NumParams;
        public byte IsVararg;
        public byte MaxStackSize;
        public List<int> LineInfo = new();
        public List<LuaLocalVar> Locals = new();
        public List<string> Upvalues = new();
        public List<LuaConstant> Constants = new();
        public List<LuaProto> Protos = new();
        public List<uint> Code = new();
    }

    private sealed class BytecodeReader
    {
        private readonly byte[] _data;
        public int Position { get; set; }
        public bool LittleEndian { get; set; } = true;
        public int IntSize { get; set; } = 4;
        public int SizeTSize { get; set; } = 8;
        public int NumberSize { get; set; } = 4;

        public BytecodeReader(byte[] data) => _data = data;

        public bool CanRead(int count) => Position + count <= _data.Length;

        public byte ReadByte()
        {
            if (!CanRead(1))
                throw new EndOfStreamException("Unexpected end of Lua bytecode.");
            return _data[Position++];
        }

        public byte[] ReadBytes(int count)
        {
            if (!CanRead(count))
                throw new EndOfStreamException("Unexpected end of Lua bytecode.");
            var slice = new byte[count];
            Buffer.BlockCopy(_data, Position, slice, 0, count);
            Position += count;
            return slice;
        }

        public uint ReadUInt32()
        {
            var b = ReadBytes(4);
            if (!LittleEndian) Array.Reverse(b);
            return BitConverter.ToUInt32(b, 0);
        }

        public int ReadInt()
        {
            if (IntSize == 8)
            {
                var b = ReadBytes(8);
                if (!LittleEndian) Array.Reverse(b);
                return checked((int)BitConverter.ToInt64(b, 0));
            }
            var b4 = ReadBytes(4);
            if (!LittleEndian) Array.Reverse(b4);
            return BitConverter.ToInt32(b4, 0);
        }

        public long ReadSizeT()
        {
            if (SizeTSize == 8)
            {
                var b = ReadBytes(8);
                if (!LittleEndian) Array.Reverse(b);
                return BitConverter.ToInt64(b, 0);
            }
            var b4 = ReadBytes(4);
            if (!LittleEndian) Array.Reverse(b4);
            return BitConverter.ToUInt32(b4, 0);
        }

        public double ReadNumber()
        {
            if (NumberSize == 4)
            {
                var b4 = ReadBytes(4);
                if (!LittleEndian) Array.Reverse(b4);
                return BitConverter.ToSingle(b4, 0);
            }
            var b8 = ReadBytes(8);
            if (!LittleEndian) Array.Reverse(b8);
            return BitConverter.ToDouble(b8, 0);
        }

        public string ReadLuaString()
        {
            long len = ReadSizeT();
            if (len <= 0)
                return "";
            if (len > _data.Length - Position)
                throw new InvalidDataException($"Invalid Lua string length {len}.");

            var bytes = ReadBytes((int)len);
            int actualLen = bytes.Length;
            while (actualLen > 0 && bytes[actualLen - 1] == 0)
                actualLen--;

            return DecodeText(bytes.AsSpan(0, actualLen));
        }
    }

    public static ERLuaDecodeResult Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return new ERLuaDecodeResult("", false, "Empty file", "");

        if (bytes.Length >= 5 && bytes[0] == 0x1B && bytes[1] == (byte)'L' && bytes[2] == (byte)'u' && bytes[3] == (byte)'a')
        {
            byte version = bytes[4];
            if (version == 0x50)
            {
                try
                {
                    return DecodeLua50(bytes.ToArray());
                }
                catch (Exception ex)
                {
                    var hexPreview = BitConverter.ToString(bytes[..Math.Min(32, bytes.Length)].ToArray()).Replace("-", " ");
                    var fallback = $"-- Failed to decompile Lua 5.0 chunk: {ex.Message}\n-- Header bytes: {hexPreview}\n";
                    return new ERLuaDecodeResult(fallback, true, $"Lua 5.0 bytecode (decode error: {ex.Message})", fallback);
                }
            }

            if (version == 0x51)
            {
                var info = DecodeLua51Summary(bytes.ToArray());
                return new ERLuaDecodeResult(info, true, "Lua 5.1 / HavokScript bytecode (disassembly view)", info);
            }

            var unknownInfo = $"-- Compiled Lua bytecode (version 0x{version:X2}, {bytes.Length} bytes)\n";
            return new ERLuaDecodeResult(unknownInfo, true, $"Lua 0x{version:X2} bytecode", unknownInfo);
        }

        var text = DecodeText(bytes);
        return new ERLuaDecodeResult(text, false, "Plain Lua source", "");
    }

    private static ERLuaDecodeResult DecodeLua50(byte[] data)
    {
        var r = new BytecodeReader(data) { Position = 4 };
        byte version = r.ReadByte();
        byte endian = r.ReadByte();
        byte intSize = r.ReadByte();
        byte sizeTSize = r.ReadByte();
        byte instrSize = r.ReadByte();
        byte sizeOp = r.ReadByte();
        byte sizeA = r.ReadByte();
        byte sizeB = r.ReadByte();
        byte sizeC = r.ReadByte();
        byte numberSize = r.ReadByte();

        r.LittleEndian = endian != 0;
        r.IntSize = intSize > 0 ? intSize : 4;
        r.SizeTSize = sizeTSize > 0 ? sizeTSize : 8;
        r.NumberSize = numberSize > 0 ? numberSize : 4;

        // Skip TEST_NUMBER
        _ = r.ReadNumber();

        int posOp = 0;
        int posC = sizeOp;
        int posB = posC + sizeC;
        int posBx = posC;
        int posA = posB + sizeB;
        int maxArgBx = (1 << (sizeB + sizeC)) - 1;
        int maxArgSBx = maxArgBx >> 1;

        var header = new LuaHeader
        {
            Version = version,
            LittleEndian = r.LittleEndian,
            IntSize = r.IntSize,
            SizeTSize = r.SizeTSize,
            InstrSize = instrSize > 0 ? instrSize : 4,
            SizeOp = sizeOp,
            SizeA = sizeA,
            SizeB = sizeB,
            SizeC = sizeC,
            NumberSize = r.NumberSize,
            PosOp = posOp,
            PosC = posC,
            PosB = posB,
            PosBx = posBx,
            PosA = posA,
            MaxArgBx = maxArgBx,
            MaxArgSBx = maxArgSBx
        };

        var root = LoadFunction(r, header);

        var disasmSb = new StringBuilder();
        DisassembleProto(root, header, disasmSb, "main", 0);

        var srcSb = new StringBuilder();
        srcSb.AppendLine($"-- Decompiled from Lua 5.0 bytecode ({(header.SizeTSize == 8 ? "64-bit" : "32-bit")}, {(header.NumberSize == 4 ? "float" : "double")})");
        if (!string.IsNullOrWhiteSpace(root.SourceName))
            srcSb.AppendLine($"-- Source: {root.SourceName}");
        srcSb.AppendLine();
        DecompileProtoBody(root, header, srcSb, indent: 0, Array.Empty<string>());

        var fmt = $"Lua 5.0 ({(header.SizeTSize == 8 ? "64-bit" : "32-bit")}, {(header.NumberSize == 4 ? "float" : "double")}) — {CountProtos(root)} function(s)";
        return new ERLuaDecodeResult(srcSb.ToString(), true, fmt, disasmSb.ToString());
    }

    private static LuaProto LoadFunction(BytecodeReader r, LuaHeader h)
    {
        var f = new LuaProto
        {
            SourceName = r.ReadLuaString(),
            LineDefined = r.ReadInt(),
            Nups = r.ReadByte(),
            NumParams = r.ReadByte(),
            IsVararg = r.ReadByte(),
            MaxStackSize = r.ReadByte()
        };

        // 1. LoadLines
        int lineCount = r.ReadInt();
        f.LineInfo.Capacity = Math.Max(0, lineCount);
        for (int i = 0; i < lineCount; i++)
            f.LineInfo.Add(r.ReadInt());

        // 2. LoadLocals
        int localCount = r.ReadInt();
        f.Locals.Capacity = Math.Max(0, localCount);
        for (int i = 0; i < localCount; i++)
        {
            var name = r.ReadLuaString();
            int startPc = r.ReadInt();
            int endPc = r.ReadInt();
            f.Locals.Add(new LuaLocalVar(name, startPc, endPc));
        }

        // 3. LoadUpvalues
        int upvalCount = r.ReadInt();
        f.Upvalues.Capacity = Math.Max(0, upvalCount);
        for (int i = 0; i < upvalCount; i++)
            f.Upvalues.Add(r.ReadLuaString());

        // 4. LoadConstants (constants + nested protos)
        int kCount = r.ReadInt();
        f.Constants.Capacity = Math.Max(0, kCount);
        for (int i = 0; i < kCount; i++)
        {
            byte tag = r.ReadByte();
            var c = new LuaConstant { Tag = tag };
            switch (tag)
            {
                case 0: // LUA_TNIL
                    break;
                case 1: // LUA_TBOOLEAN
                    c.BoolVal = r.ReadByte() != 0;
                    break;
                case 3: // LUA_TNUMBER
                    c.NumVal = r.ReadNumber();
                    break;
                case 4: // LUA_TSTRING
                    c.StrVal = r.ReadLuaString();
                    break;
                default:
                    throw new InvalidDataException($"Unknown Lua 5.0 constant tag {tag} at constant {i}.");
            }
            f.Constants.Add(c);
        }

        int pCount = r.ReadInt();
        f.Protos.Capacity = Math.Max(0, pCount);
        for (int i = 0; i < pCount; i++)
            f.Protos.Add(LoadFunction(r, h));

        // 5. LoadCode
        int codeCount = r.ReadInt();
        f.Code.Capacity = Math.Max(0, codeCount);
        for (int i = 0; i < codeCount; i++)
            f.Code.Add(r.ReadUInt32());

        return f;
    }

    private static (Lua50OpCode Op, int A, int B, int C, int Bx, int SBx) DecodeInstr(uint instr, LuaHeader h)
    {
        int op = (int)((instr >> h.PosOp) & ((1u << h.SizeOp) - 1));
        int a = (int)((instr >> h.PosA) & ((1u << h.SizeA) - 1));
        int b = (int)((instr >> h.PosB) & ((1u << h.SizeB) - 1));
        int c = (int)((instr >> h.PosC) & ((1u << h.SizeC) - 1));
        int bx = (int)((instr >> h.PosBx) & ((1u << (h.SizeB + h.SizeC)) - 1));
        int sbx = bx - h.MaxArgSBx;
        return ((Lua50OpCode)op, a, b, c, bx, sbx);
    }

    private static void DecompileProtoBody(
        LuaProto proto,
        LuaHeader h,
        StringBuilder sb,
        int indent,
        IReadOnlyList<string> boundUpvalueNames)
    {
        var regs = new string[Math.Max(proto.MaxStackSize + 8, 64)];
        var isLocal = new bool[regs.Length];
        var declaredLocal = new bool[regs.Length];
        var localNames = new string[regs.Length];

        // Assign parameter names
        for (int p = 0; p < proto.NumParams && p < regs.Length; p++)
        {
            var pname = FindLocalNameAt(proto, p, 0) ?? $"arg{p}";
            pname = SanitizeIdentifier(pname, $"arg{p}");
            localNames[p] = pname;
            regs[p] = pname;
            isLocal[p] = true;
            declaredLocal[p] = true;
        }

        // Pre-populate debug local names for non-parameter slots when unambiguous
        for (int i = proto.NumParams; i < proto.Locals.Count && i < regs.Length; i++)
        {
            var l = proto.Locals[i];
            if (!string.IsNullOrWhiteSpace(l.Name) && l.Name != "(for index)" && l.Name != "(for limit)" && l.Name != "(for step)")
            {
                localNames[i] = SanitizeIdentifier(l.Name, $"loc_{i}");
            }
        }

        string RegName(int r) =>
            r >= 0 && r < regs.Length && !string.IsNullOrEmpty(regs[r])
                ? regs[r]
                : (r >= 0 && r < localNames.Length && !string.IsNullOrEmpty(localNames[r]) ? localNames[r] : $"r{r}");

        string RkExpr(int x)
        {
            if (x >= Lua50MaxStack)
            {
                int kIdx = x - Lua50MaxStack;
                return kIdx >= 0 && kIdx < proto.Constants.Count ? proto.Constants[kIdx].ToLuaLiteral() : $"K[{kIdx}]";
            }
            return RegName(x);
        }

        string KStr(int kIdx) =>
            kIdx >= 0 && kIdx < proto.Constants.Count ? proto.Constants[kIdx].StrVal : $"K_{kIdx}";

        string KLiteral(int kIdx) =>
            kIdx >= 0 && kIdx < proto.Constants.Count ? proto.Constants[kIdx].ToLuaLiteral() : $"K[{kIdx}]";

        string UpvalName(int idx)
        {
            if (idx >= 0 && idx < boundUpvalueNames.Count && !string.IsNullOrEmpty(boundUpvalueNames[idx]))
                return boundUpvalueNames[idx];
            if (idx >= 0 && idx < proto.Upvalues.Count && !string.IsNullOrEmpty(proto.Upvalues[idx]))
                return SanitizeIdentifier(proto.Upvalues[idx], $"upval_{idx}");
            return $"upval_{idx}";
        }

        void AssignReg(int reg, string expr, int pc, bool forceLocalStatement = false)
        {
            if (reg < 0 || reg >= regs.Length)
                return;

            var dbgName = FindLocalNameAt(proto, reg, pc);
            if (!string.IsNullOrWhiteSpace(dbgName))
            {
                var clean = SanitizeIdentifier(dbgName, $"loc_{reg}");
                if (!declaredLocal[reg])
                {
                    declaredLocal[reg] = true;
                    isLocal[reg] = true;
                    localNames[reg] = clean;
                    regs[reg] = clean;
                    AppendIndented(sb, indent, $"local {clean} = {expr}");
                    return;
                }

                if (forceLocalStatement || isLocal[reg])
                {
                    localNames[reg] = clean;
                    regs[reg] = clean;
                    AppendIndented(sb, indent, $"{clean} = {expr}");
                    return;
                }
            }

            if (forceLocalStatement)
            {
                var name = !string.IsNullOrEmpty(localNames[reg]) ? localNames[reg] : $"loc_{reg}";
                var kw = declaredLocal[reg] ? "" : "local ";
                declaredLocal[reg] = true;
                isLocal[reg] = true;
                localNames[reg] = name;
                regs[reg] = name;
                AppendIndented(sb, indent, $"{kw}{name} = {expr}");
                return;
            }

            // Pure expression folding into virtual register when not a named local
            if (isLocal[reg] && declaredLocal[reg])
            {
                AppendIndented(sb, indent, $"{localNames[reg]} = {expr}");
                regs[reg] = localNames[reg];
            }
            else
            {
                regs[reg] = expr;
            }
        }

        // Track active structured control-flow closing PCs
        // BlockKind: "if", "else", "while", "for"
        var blockStack = new Stack<(string Kind, int ClosePc, int ElseTargetPc, string LoopStepHeader)>();
        var selfMethodCalls = new HashSet<int>(); // tracks register A that received OP_SELF (so CALL renders obj:Method)
        var tableBuilders = new Dictionary<int, List<string>>();

        void CloseBlocksAt(int pc)
        {
            while (blockStack.Count > 0 && blockStack.Peek().ClosePc <= pc)
            {
                var blk = blockStack.Pop();
                indent = Math.Max(0, indent - 1);
                if (blk.Kind == "if" && blk.ElseTargetPc > pc)
                {
                    AppendIndented(sb, indent, "else");
                    blockStack.Push(("else", blk.ElseTargetPc, -1, ""));
                    indent++;
                }
                else
                {
                    AppendIndented(sb, indent, "end");
                }
            }
        }

        int codeCount = proto.Code.Count;
        for (int pc = 0; pc < codeCount; pc++)
        {
            CloseBlocksAt(pc);

            var (op, a, b, c, bx, sbx) = DecodeInstr(proto.Code[pc], h);
            switch (op)
            {
                case Lua50OpCode.Move:
                    selfMethodCalls.Remove(a);
                    AssignReg(a, RegName(b), pc);
                    break;

                case Lua50OpCode.LoadK:
                    selfMethodCalls.Remove(a);
                    AssignReg(a, KLiteral(bx), pc);
                    break;

                case Lua50OpCode.LoadBool:
                    selfMethodCalls.Remove(a);
                    AssignReg(a, b != 0 ? "true" : "false", pc);
                    if (c != 0)
                        pc++; // skip next instruction
                    break;

                case Lua50OpCode.LoadNil:
                    for (int r = a; r <= b && r < regs.Length; r++)
                    {
                        selfMethodCalls.Remove(r);
                        AssignReg(r, "nil", pc);
                    }
                    break;

                case Lua50OpCode.GetUpval:
                    selfMethodCalls.Remove(a);
                    AssignReg(a, UpvalName(b), pc);
                    break;

                case Lua50OpCode.GetGlobal:
                    selfMethodCalls.Remove(a);
                    var gName = KStr(bx);
                    AssignReg(a, IsValidLuaIdentifier(gName) ? gName : $"_G[{QuoteLuaString(gName)}]", pc);
                    break;

                case Lua50OpCode.GetTable:
                {
                    selfMethodCalls.Remove(a);
                    var key = RkExpr(c);
                    var expr = FormatTableAccess(RegName(b), key);
                    AssignReg(a, expr, pc);
                    break;
                }

                case Lua50OpCode.SetGlobal:
                {
                    var gTarget = KStr(bx);
                    var lhs = IsValidLuaIdentifier(gTarget) ? gTarget : $"_G[{QuoteLuaString(gTarget)}]";
                    AppendIndented(sb, indent, $"{lhs} = {RegName(a)}");
                    break;
                }

                case Lua50OpCode.SetUpval:
                    AppendIndented(sb, indent, $"{UpvalName(b)} = {RegName(a)}");
                    break;

                case Lua50OpCode.SetTable:
                {
                    var key = RkExpr(b);
                    var val = RkExpr(c);
                    var tbl = RegName(a);
                    AppendIndented(sb, indent, $"{FormatTableAccess(tbl, key)} = {val}");
                    break;
                }

                case Lua50OpCode.NewTable:
                    selfMethodCalls.Remove(a);
                    tableBuilders[a] = new List<string>();
                    AssignReg(a, "{}", pc);
                    break;

                case Lua50OpCode.Self:
                {
                    // R(A+1) := R(B); R(A) := R(B)[RK(C)]
                    regs[a + 1] = RegName(b);
                    var methodKey = RkExpr(c);
                    var methodName = StripQuotesIfSimpleIdent(methodKey);
                    regs[a] = methodName != null ? $"{RegName(b)}:{methodName}" : FormatTableAccess(RegName(b), methodKey);
                    if (methodName != null)
                        selfMethodCalls.Add(a);
                    break;
                }

                case Lua50OpCode.Add:
                    AssignReg(a, $"({RkExpr(b)} + {RkExpr(c)})", pc);
                    break;
                case Lua50OpCode.Sub:
                    AssignReg(a, $"({RkExpr(b)} - {RkExpr(c)})", pc);
                    break;
                case Lua50OpCode.Mul:
                    AssignReg(a, $"({RkExpr(b)} * {RkExpr(c)})", pc);
                    break;
                case Lua50OpCode.Div:
                    AssignReg(a, $"({RkExpr(b)} / {RkExpr(c)})", pc);
                    break;
                case Lua50OpCode.Pow:
                    AssignReg(a, $"({RkExpr(b)} ^ {RkExpr(c)})", pc);
                    break;
                case Lua50OpCode.Unm:
                    AssignReg(a, $"(-{RegName(b)})", pc);
                    break;
                case Lua50OpCode.Not:
                    AssignReg(a, $"(not {RegName(b)})", pc);
                    break;

                case Lua50OpCode.Concat:
                {
                    var parts = new List<string>();
                    for (int r = b; r <= c; r++)
                        parts.Add(RegName(r));
                    AssignReg(a, $"({string.Join(" .. ", parts)})", pc);
                    break;
                }

                case Lua50OpCode.Eq:
                case Lua50OpCode.Lt:
                case Lua50OpCode.Le:
                {
                    // In Lua 5.0: if ((RK(B) op RK(C)) ~= A) then pc++
                    // Usually followed by JMP sBx. When condition matches A, it does NOT skip JMP -> jumps to false branch.
                    // So when A == 0, condition to ENTER the 'then' block (pc+2) is (B op C); when A == 1, it is not(B op C) (or negated op).
                    string cond = FormatComparison(op, a, RkExpr(b), RkExpr(c));
                    if (pc + 1 < codeCount)
                    {
                        var next = DecodeInstr(proto.Code[pc + 1], h);
                        if (next.Op == Lua50OpCode.Jmp)
                        {
                            int targetPc = pc + 2 + next.SBx;
                            if (targetPc > pc + 1 && targetPc <= codeCount)
                            {
                                int elseTarget = CheckPrecedingElseJump(proto, h, targetPc);
                                AppendIndented(sb, indent, $"if {cond} then");
                                blockStack.Push(("if", targetPc, elseTarget, ""));
                                indent++;
                                pc++; // consume JMP
                                break;
                            }
                        }
                    }
                    AppendIndented(sb, indent, $"-- cond: {cond}");
                    break;
                }

                case Lua50OpCode.Test:
                {
                    // if (R(B) <=> C) then R(A) := R(B) else pc++
                    // Followed by JMP sBx: if R(B) does NOT match C, skip JMP and enter then-block; if it matches, take JMP.
                    // Wait: in Lua 5.0 lvm.c: if (!(l_isfalse(rb) == c)) pc++; else SET(ra, rb);
                    // When C == 0 (truthy test for 'if x then'): if false -> skips pc++ and takes JMP to else/end!
                    string expr = RegName(b);
                    string cond = c == 0 ? expr : $"not ({expr})";
                    if (pc + 1 < codeCount)
                    {
                        var next = DecodeInstr(proto.Code[pc + 1], h);
                        if (next.Op == Lua50OpCode.Jmp)
                        {
                            int targetPc = pc + 2 + next.SBx;
                            if (targetPc > pc + 1 && targetPc <= codeCount)
                            {
                                int elseTarget = CheckPrecedingElseJump(proto, h, targetPc);
                                AppendIndented(sb, indent, $"if {cond} then");
                                blockStack.Push(("if", targetPc, elseTarget, ""));
                                indent++;
                                pc++; // consume JMP
                                break;
                            }
                        }
                    }
                    AssignReg(a, expr, pc);
                    break;
                }

                case Lua50OpCode.Jmp:
                {
                    int targetPc = pc + 1 + sbx;
                    // Check if this JMP is the 'else' jump right at the end of an 'if' block
                    if (blockStack.Count > 0 && blockStack.Peek().Kind == "if" && blockStack.Peek().ClosePc == pc + 1 && targetPc > pc + 1)
                    {
                        // Handled cleanly when CloseBlocksAt(pc + 1) runs
                        break;
                    }
                    if (sbx < 0)
                    {
                        // Loop back-edge (do not emit raw goto, keep valid Lua)
                        AppendIndented(sb, indent, $"-- loop jump back to pc {targetPc}");
                    }
                    else
                    {
                        AppendIndented(sb, indent, $"-- jump forward to pc {targetPc}");
                    }
                    break;
                }

                case Lua50OpCode.Call:
                case Lua50OpCode.TailCall:
                {
                    var callee = RegName(a);
                    bool isSelfCall = selfMethodCalls.Remove(a);
                    var args = new List<string>();
                    if (b == 0)
                    {
                        // Top-of-stack varargs from previous call
                        args.Add("...");
                    }
                    else
                    {
                        int firstArg = isSelfCall ? a + 2 : a + 1;
                        int lastArg = a + b - 1;
                        for (int r = firstArg; r <= lastArg; r++)
                            args.Add(RegName(r));
                    }

                    var callExpr = $"{callee}({string.Join(", ", args)})";

                    if (op == Lua50OpCode.TailCall)
                    {
                        AppendIndented(sb, indent, $"return {callExpr}");
                        break;
                    }

                    if (c == 1)
                    {
                        // 0 return values (statement call)
                        AppendIndented(sb, indent, callExpr);
                    }
                    else if (c == 2)
                    {
                        AssignReg(a, callExpr, pc);
                    }
                    else
                    {
                        int numRet = c == 0 ? 1 : c - 1;
                        if (numRet == 1)
                        {
                            AssignReg(a, callExpr, pc);
                        }
                        else
                        {
                            var lhs = new List<string>();
                            for (int r = a; r < a + numRet; r++)
                            {
                                var nm = FindLocalNameAt(proto, r, pc) ?? $"ret_{r}";
                                nm = SanitizeIdentifier(nm, $"ret_{r}");
                                declaredLocal[r] = true;
                                isLocal[r] = true;
                                localNames[r] = nm;
                                regs[r] = nm;
                                lhs.Add(nm);
                            }
                            AppendIndented(sb, indent, $"local {string.Join(", ", lhs)} = {callExpr}");
                        }
                    }
                    break;
                }

                case Lua50OpCode.Return:
                {
                    if (pc == codeCount - 1 && b == 1)
                    {
                        // Implicit final return in top-level/function chunk
                        break;
                    }
                    if (b == 1)
                    {
                        AppendIndented(sb, indent, "return");
                    }
                    else if (b == 0)
                    {
                        AppendIndented(sb, indent, $"return {RegName(a)}");
                    }
                    else
                    {
                        var rets = new List<string>();
                        for (int r = a; r < a + b - 1; r++)
                            rets.Add(RegName(r));
                        AppendIndented(sb, indent, $"return {string.Join(", ", rets)}");
                    }
                    break;
                }

                case Lua50OpCode.ForLoop:
                {
                    // Lua 5.0 numeric for: R(A) += R(A+2); if R(A) <= R(A+1) then pc += sBx
                    var idxVar = FindLocalNameAt(proto, a, pc) ?? $"i_{a}";
                    idxVar = SanitizeIdentifier(idxVar, $"i_{a}");
                    AppendIndented(sb, indent, $"for {idxVar} = {RegName(a)}, {RegName(a + 1)}, {RegName(a + 2)} do");
                    AppendIndented(sb, indent + 1, $"-- numeric for body (target pc {pc + 1 + sbx})");
                    AppendIndented(sb, indent, "end");
                    break;
                }

                case Lua50OpCode.TForPrep:
                {
                    int loopPc = pc + 1 + sbx;
                    if (loopPc > pc && loopPc < codeCount)
                    {
                        var iterExpr = RegName(a);
                        var varName = FindLocalNameAt(proto, a + 2, pc + 1) ?? $"v_{a + 2}";
                        varName = SanitizeIdentifier(varName, $"v_{a + 2}");
                        regs[a + 2] = varName;
                        isLocal[a + 2] = true;
                        declaredLocal[a + 2] = true;
                        localNames[a + 2] = varName;
                        AppendIndented(sb, indent, $"for {varName} in {iterExpr} do");
                        blockStack.Push(("for", loopPc + 1, -1, ""));
                        indent++;
                    }
                    break;
                }

                case Lua50OpCode.TForLoop:
                    // Handled by TForPrep block closing at loopPc + 1
                    break;

                case Lua50OpCode.SetList:
                case Lua50OpCode.SetListO:
                {
                    int nElems = op == Lua50OpCode.SetListO ? 1 : (bx % 32) + 1; // LFIELDS_PER_FLUSH = 32 in Lua 5.0
                    var items = new List<string>();
                    for (int k = 1; k <= nElems && a + k < regs.Length; k++)
                        items.Add(RegName(a + k));
                    var tbl = RegName(a);
                    if (tbl == "{}" && items.Count > 0)
                    {
                        AssignReg(a, "{ " + string.Join(", ", items) + " }", pc);
                    }
                    else if (items.Count > 0)
                    {
                        AppendIndented(sb, indent, $"-- table list init for {tbl}: {{ {string.Join(", ", items)} }}");
                    }
                    break;
                }

                case Lua50OpCode.Close:
                    break;

                case Lua50OpCode.Closure:
                {
                    if (bx >= 0 && bx < proto.Protos.Count)
                    {
                        var child = proto.Protos[bx];
                        var upvalNames = new List<string>(child.Nups);
                        // Consume Nups pseudo-instructions (MOVE or GETUPVAL) immediately following CLOSURE
                        for (int u = 0; u < child.Nups && pc + 1 < codeCount; u++)
                        {
                            pc++;
                            var uInstr = DecodeInstr(proto.Code[pc], h);
                            if (uInstr.Op == Lua50OpCode.Move)
                                upvalNames.Add(RegName(uInstr.B));
                            else if (uInstr.Op == Lua50OpCode.GetUpval)
                                upvalNames.Add(UpvalName(uInstr.B));
                            else
                                upvalNames.Add($"upval_{u}");
                        }

                        var paramList = new List<string>();
                        for (int p = 0; p < child.NumParams; p++)
                        {
                            var pn = FindLocalNameAt(child, p, 0) ?? $"arg{p}";
                            paramList.Add(SanitizeIdentifier(pn, $"arg{p}"));
                        }
                        if ((child.IsVararg & 2) != 0)
                            paramList.Add("...");

                        // Peek next instruction: if it is SETGLOBAL or SETTABLE or SETLOCAL, emit clean named function!
                        if (pc + 1 < codeCount)
                        {
                            var next = DecodeInstr(proto.Code[pc + 1], h);
                            if (next.Op == Lua50OpCode.SetGlobal && next.A == a)
                            {
                                var fnGlobal = KStr(next.Bx);
                                var lhs = IsValidLuaIdentifier(fnGlobal) ? fnGlobal : SanitizeIdentifier(fnGlobal, $"Func_{bx}");
                                AppendIndented(sb, indent, $"function {lhs}({string.Join(", ", paramList)})");
                                DecompileProtoBody(child, h, sb, indent + 1, upvalNames);
                                AppendIndented(sb, indent, "end");
                                sb.AppendLine();
                                pc++; // consume SETGLOBAL
                                break;
                            }
                            if (next.Op == Lua50OpCode.SetTable && next.C == a)
                            {
                                var tblName = RegName(next.A);
                                var keyExpr = RkExpr(next.B);
                                var keyIdent = StripQuotesIfSimpleIdent(keyExpr);
                                if (keyIdent != null && IsValidLuaIdentifier(tblName.Replace(".", "")))
                                {
                                    AppendIndented(sb, indent, $"function {tblName}.{keyIdent}({string.Join(", ", paramList)})");
                                    DecompileProtoBody(child, h, sb, indent + 1, upvalNames);
                                    AppendIndented(sb, indent, "end");
                                    sb.AppendLine();
                                    pc++; // consume SETTABLE
                                    break;
                                }
                            }
                        }

                        var dbgFnName = FindLocalNameAt(proto, a, pc);
                        if (!string.IsNullOrWhiteSpace(dbgFnName))
                        {
                            var clean = SanitizeIdentifier(dbgFnName, $"fn_{bx}");
                            declaredLocal[a] = true;
                            isLocal[a] = true;
                            localNames[a] = clean;
                            regs[a] = clean;
                            AppendIndented(sb, indent, $"local function {clean}({string.Join(", ", paramList)})");
                            DecompileProtoBody(child, h, sb, indent + 1, upvalNames);
                            AppendIndented(sb, indent, "end");
                        }
                        else
                        {
                            var anonName = $"_fn_{bx}";
                            regs[a] = anonName;
                            AppendIndented(sb, indent, $"local {anonName} = function({string.Join(", ", paramList)})");
                            DecompileProtoBody(child, h, sb, indent + 1, upvalNames);
                            AppendIndented(sb, indent, "end");
                        }
                    }
                    break;
                }
            }
        }

        CloseBlocksAt(codeCount + 1);
    }

    private static int CheckPrecedingElseJump(LuaProto proto, LuaHeader h, int targetPc)
    {
        if (targetPc - 1 >= 0 && targetPc - 1 < proto.Code.Count)
        {
            var prev = DecodeInstr(proto.Code[targetPc - 1], h);
            if (prev.Op == Lua50OpCode.Jmp && prev.SBx > 0)
            {
                int elseEnd = targetPc + prev.SBx;
                if (elseEnd <= proto.Code.Count)
                    return elseEnd;
            }
        }
        return -1;
    }

    private static string FormatComparison(Lua50OpCode op, int a, string lhs, string rhs)
    {
        // In Lua 5.0: A == 0 tests (lhs op rhs) as true branch; A == 1 tests negated
        return (op, a) switch
        {
            (Lua50OpCode.Eq, 0) => $"({lhs} == {rhs})",
            (Lua50OpCode.Eq, _) => $"({lhs} ~= {rhs})",
            (Lua50OpCode.Lt, 0) => $"({lhs} < {rhs})",
            (Lua50OpCode.Lt, _) => $"({lhs} >= {rhs})",
            (Lua50OpCode.Le, 0) => $"({lhs} <= {rhs})",
            (Lua50OpCode.Le, _) => $"({lhs} > {rhs})",
            _ => $"({lhs} == {rhs})"
        };
    }

    private static void DisassembleProto(LuaProto proto, LuaHeader h, StringBuilder sb, string label, int depth)
    {
        var pad = new string(' ', depth * 2);
        sb.AppendLine($"{pad}; Function '{label}' (line={proto.LineDefined}, params={proto.NumParams}, nups={proto.Nups}, maxStack={proto.MaxStackSize}, code={proto.Code.Count}, consts={proto.Constants.Count})");
        for (int pc = 0; pc < proto.Code.Count; pc++)
        {
            var (op, a, b, c, bx, sbx) = DecodeInstr(proto.Code[pc], h);
            int line = pc < proto.LineInfo.Count ? proto.LineInfo[pc] : 0;
            string extra = op switch
            {
                Lua50OpCode.LoadK or Lua50OpCode.GetGlobal or Lua50OpCode.SetGlobal when bx >= 0 && bx < proto.Constants.Count
                    => $" ; {proto.Constants[bx].ToLuaLiteral()}",
                Lua50OpCode.Jmp or Lua50OpCode.ForLoop or Lua50OpCode.TForPrep
                    => $" ; sBx={sbx} -> pc {pc + 1 + sbx}",
                _ => ""
            };
            sb.AppendLine($"{pad}  [{pc:D4}] (L{line:D3}) {op,-10} A={a,-3} B={b,-3} C={c,-3} Bx={bx}{extra}");
        }
        sb.AppendLine();

        for (int i = 0; i < proto.Protos.Count; i++)
            DisassembleProto(proto.Protos[i], h, sb, $"{label}.sub{i}", depth + 1);
    }

    private static string DecodeLua51Summary(byte[] data)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"-- Compiled Lua 5.1 / HavokScript bytecode ({data.Length} bytes)");
        sb.AppendLine("-- Readable string constants extracted from chunk:");
        int runStart = -1;
        var found = new HashSet<string>();
        for (int i = 12; i < data.Length; i++)
        {
            byte b = data[i];
            if (b >= 0x20 && b <= 0x7E)
            {
                if (runStart < 0) runStart = i;
            }
            else
            {
                if (runStart >= 0 && i - runStart >= 3)
                {
                    var s = Encoding.ASCII.GetString(data, runStart, i - runStart);
                    if (found.Add(s))
                        sb.AppendLine($"--   {s}");
                }
                runStart = -1;
            }
        }
        return sb.ToString();
    }

    private static int CountProtos(LuaProto p) => 1 + p.Protos.Sum(CountProtos);

    private static string FindLocalNameAt(LuaProto proto, int regIndex, int pc)
    {
        // Active locals in Lua debug info are ordered by slot index within [startPc, endPc]
        int slot = 0;
        foreach (var l in proto.Locals)
        {
            if (l.StartPc <= pc + 1 && (l.EndPc == 0 || pc <= l.EndPc))
            {
                if (slot == regIndex && !string.IsNullOrWhiteSpace(l.Name))
                    return l.Name;
                slot++;
            }
        }
        if (regIndex >= 0 && regIndex < proto.Locals.Count && !string.IsNullOrWhiteSpace(proto.Locals[regIndex].Name))
            return proto.Locals[regIndex].Name;
        return null;
    }

    private static string FormatTableAccess(string tableExpr, string keyExpr)
    {
        var ident = StripQuotesIfSimpleIdent(keyExpr);
        return ident != null ? $"{tableExpr}.{ident}" : $"{tableExpr}[{keyExpr}]";
    }

    private static string StripQuotesIfSimpleIdent(string expr)
    {
        if (expr.Length >= 3 && ((expr[0] == '"' && expr[^1] == '"') || (expr[0] == '\'' && expr[^1] == '\'')))
        {
            var inner = expr[1..^1];
            if (IsValidLuaIdentifier(inner))
                return inner;
        }
        return null;
    }

    private static bool IsValidLuaIdentifier(string s)
    {
        if (string.IsNullOrEmpty(s))
            return false;
        if (!(char.IsLetter(s[0]) || s[0] == '_'))
            return false;
        for (int i = 1; i < s.Length; i++)
        {
            if (!(char.IsLetterOrDigit(s[i]) || s[i] == '_'))
                return false;
        }
        return s is not ("and" or "break" or "do" or "else" or "elseif" or "end" or "false" or "for"
            or "function" or "if" or "in" or "local" or "nil" or "not" or "or" or "repeat"
            or "return" or "then" or "true" or "until" or "while");
    }

    private static string SanitizeIdentifier(string name, string fallback)
    {
        if (string.IsNullOrWhiteSpace(name))
            return fallback;
        var sb = new StringBuilder(name.Length);
        foreach (char c in name)
            sb.Append(char.IsLetterOrDigit(c) || c == '_' ? c : '_');
        var res = sb.ToString();
        if (res.Length == 0 || char.IsDigit(res[0]))
            res = "_" + res;
        return IsValidLuaIdentifier(res) ? res : fallback;
    }

    private static string FormatLuaNumber(double d)
    {
        if (double.IsNaN(d)) return "0/0";
        if (double.IsPositiveInfinity(d)) return "math.huge";
        if (double.IsNegativeInfinity(d)) return "-math.huge";
        return Math.Abs(d - Math.Round(d)) < 1e-6 && Math.Abs(d) < 1e9
            ? ((long)Math.Round(d)).ToString(CultureInfo.InvariantCulture)
            : d.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static string QuoteLuaString(string s)
    {
        var sb = new StringBuilder(s.Length + 4);
        sb.Append('"');
        foreach (char c in s)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (c < 0x20)
                        sb.Append($"\\{(int)c:D3}");
                    else
                        sb.Append(c);
                    break;
            }
        }
        sb.Append('"');
        return sb.ToString();
    }

    private static string DecodeText(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
            return "";

        try
        {
            var utf8Strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
            return utf8Strict.GetString(bytes);
        }
        catch
        {
            return ShiftJisEncoding.GetString(bytes);
        }
    }

    private static void AppendIndented(StringBuilder sb, int indent, string line)
    {
        for (int i = 0; i < indent; i++)
            sb.Append("    ");
        sb.AppendLine(line);
    }
}
