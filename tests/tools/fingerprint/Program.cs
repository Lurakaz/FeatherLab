using System.Collections.Immutable;
using System.Globalization;
using System.Reflection;
using System.Reflection.Emit;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;

// print <dll> <type full name> <method> [text]
// Prints every overload's parameter types and fingerprint: the same text and hash as FeatherLab's GameCode.Fingerprint, but
// from the file's metadata, without loading any of the game's code.
if (args.Length < 3) { Console.WriteLine("print <dll> <type full name> <method> [text]"); return 2; }
using var pe = new PEReader(File.OpenRead(args[0]));
var md = pe.GetMetadataReader();
var ops = new Dictionary<int, OpCode>();
foreach (var f in typeof(OpCodes).GetFields(BindingFlags.Public | BindingFlags.Static))
    if (f.GetValue(null) is OpCode o) ops[(ushort)o.Value] = o;
int found = 0;
foreach (var th in md.TypeDefinitions)
{
    if (FullName(th) != args[1]) continue;
    foreach (var mh in md.GetTypeDefinition(th).GetMethods())
    {
        var m = md.GetMethodDefinition(mh);
        if (md.GetString(m.Name) != args[2]) continue;
        found++;
        string text = Text(m);
        var sig = m.DecodeSignature(new Names(md), null);
        Console.WriteLine($"{args[1].Split('.')[^1]}.{args[2]}({string.Join(", ", sig.ParameterTypes)}) {Hash(text)}");
        if (args.Length > 3) Console.WriteLine(text.Replace(";", "\n"));
    }
}
return found > 0 ? 0 : 1;

string FullName(TypeDefinitionHandle h)
{
    var t = md.GetTypeDefinition(h);
    string n = md.GetString(t.Name);
    if (!t.GetDeclaringType().IsNil) return FullName(t.GetDeclaringType()) + "+" + n;
    string ns = md.GetString(t.Namespace);
    return ns.Length > 0 ? ns + "." + n : n;
}

static string Hash(string text)
{
    ulong h = 14695981039346656037UL;
    foreach (byte b in Encoding.UTF8.GetBytes(text)) { h ^= b; h *= 1099511628211UL; }
    return h.ToString("x16", CultureInfo.InvariantCulture);
}

string Text(MethodDefinition m)
{
    if (m.RelativeVirtualAddress == 0) return "no body";
    byte[] il = pe.GetMethodBody(m.RelativeVirtualAddress).GetILBytes();
    var number = new Dictionary<int, int>();
    var starts = new List<int>();
    for (int i = 0; i < il.Length;) { number[i] = starts.Count; starts.Add(i); var op = Read(il, ref i); i += Size(op, il, i); }
    var ci = CultureInfo.InvariantCulture;
    var sb = new StringBuilder();
    foreach (int start in starts)
    {
        int i = start;
        var op = Read(il, ref i);
        sb.Append(op.Name);
        int at = i + Size(op, il, i);
        string Target(int off) => number.TryGetValue(off, out int n) ? "@" + n.ToString(ci) : "@?";
        switch (op.OperandType)
        {
            case OperandType.InlineNone: break;
            case OperandType.ShortInlineBrTarget: sb.Append(' ').Append(Target(at + (sbyte)il[i])); break;
            case OperandType.InlineBrTarget: sb.Append(' ').Append(Target(at + BitConverter.ToInt32(il, i))); break;
            case OperandType.InlineSwitch: { int n = BitConverter.ToInt32(il, i); for (int k = 0; k < n; k++) sb.Append(' ').Append(Target(at + BitConverter.ToInt32(il, i + 4 + 4 * k))); break; }
            case OperandType.ShortInlineI: sb.Append(' ').Append(((sbyte)il[i]).ToString(ci)); break;
            case OperandType.ShortInlineVar: sb.Append(' ').Append(((int)il[i]).ToString(ci)); break;
            case OperandType.InlineVar: sb.Append(' ').Append(((int)BitConverter.ToUInt16(il, i)).ToString(ci)); break;
            case OperandType.InlineI: sb.Append(' ').Append(BitConverter.ToInt32(il, i).ToString(ci)); break;
            case OperandType.InlineI8: sb.Append(' ').Append(BitConverter.ToInt64(il, i).ToString(ci)); break;
            case OperandType.ShortInlineR: sb.Append(" r4:").Append(BitConverter.ToInt32(il, i).ToString("x8", ci)); break;
            case OperandType.InlineR: sb.Append(" r8:").Append(BitConverter.ToInt64(il, i).ToString("x16", ci)); break;
            case OperandType.InlineString: sb.Append(" \"").Append(md.GetUserString(MetadataTokens.UserStringHandle(BitConverter.ToInt32(il, i) & 0xFFFFFF))).Append('"'); break;
            case OperandType.InlineField:
            case OperandType.InlineMethod:
            case OperandType.InlineType:
            case OperandType.InlineTok: sb.Append(' ').Append(new Names(md).Member(MetadataTokens.EntityHandle(BitConverter.ToInt32(il, i)))); break;
            default: sb.Append(" ?"); break;
        }
        sb.Append(';');
    }
    return sb.ToString();
}

OpCode Read(byte[] il, ref int i)
{
    int code = il[i++];
    if (code == 0xFE) code = 0xFE00 | il[i++];
    return ops[code];
}

static int Size(OpCode op, byte[] il, int i) => op.OperandType switch
{
    OperandType.InlineNone => 0,
    OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar => 1,
    OperandType.InlineVar => 2,
    OperandType.InlineI8 or OperandType.InlineR => 8,
    OperandType.InlineSwitch => 4 + 4 * BitConverter.ToInt32(il, i),
    _ => 4,
};

/// <summary>Short names, as System.Type.Name and MemberInfo.Name give them.</summary>
sealed class Names : ISignatureTypeProvider<string, object>
{
    private readonly MetadataReader _md;
    public Names(MetadataReader md) => _md = md;

    public string Member(EntityHandle h)
    {
        switch (h.Kind)
        {
            case HandleKind.TypeDefinition:
            case HandleKind.TypeReference:
            case HandleKind.TypeSpecification: return Type(h);
            case HandleKind.MethodDefinition: { var m = _md.GetMethodDefinition((MethodDefinitionHandle)h); return Type(m.GetDeclaringType()) + "." + _md.GetString(m.Name); }
            case HandleKind.FieldDefinition: { var f = _md.GetFieldDefinition((FieldDefinitionHandle)h); return Type(f.GetDeclaringType()) + "." + _md.GetString(f.Name); }
            case HandleKind.MemberReference: { var r = _md.GetMemberReference((MemberReferenceHandle)h); return (r.Parent.Kind == HandleKind.MethodDefinition ? Type(_md.GetMethodDefinition((MethodDefinitionHandle)r.Parent).GetDeclaringType()) : Type(r.Parent)) + "." + _md.GetString(r.Name); }
            case HandleKind.MethodSpecification: return Member(_md.GetMethodSpecification((MethodSpecificationHandle)h).Method);
            default: return "?";
        }
    }

    private string Type(EntityHandle h) => h.Kind switch
    {
        HandleKind.TypeDefinition => _md.GetString(_md.GetTypeDefinition((TypeDefinitionHandle)h).Name),
        HandleKind.TypeReference => _md.GetString(_md.GetTypeReference((TypeReferenceHandle)h).Name),
        HandleKind.TypeSpecification => _md.GetTypeSpecification((TypeSpecificationHandle)h).DecodeSignature(this, null),
        _ => "?",
    };

    public string GetPrimitiveType(PrimitiveTypeCode t) => t switch { PrimitiveTypeCode.IntPtr => "IntPtr", PrimitiveTypeCode.UIntPtr => "UIntPtr", PrimitiveTypeCode.TypedReference => "TypedReference", _ => t.ToString() };
    public string GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle h, byte k) => Type(h);
    public string GetTypeFromReference(MetadataReader r, TypeReferenceHandle h, byte k) => Type(h);
    public string GetTypeFromSpecification(MetadataReader r, object c, TypeSpecificationHandle h, byte k) => Type(h);
    public string GetSZArrayType(string e) => e + "[]";
    public string GetArrayType(string e, ArrayShape s) => e + "[]";
    public string GetPointerType(string e) => e + "*";
    public string GetByReferenceType(string e) => e + "&";
    public string GetGenericInstantiation(string g, ImmutableArray<string> a) => g;
    public string GetGenericTypeParameter(object c, int i) => "!";
    public string GetGenericMethodParameter(object c, int i) => "!";
    public string GetFunctionPointerType(MethodSignature<string> s) => "fnptr";
    public string GetModifiedType(string m, string u, bool r) => u;
    public string GetPinnedType(string e) => e;
}
