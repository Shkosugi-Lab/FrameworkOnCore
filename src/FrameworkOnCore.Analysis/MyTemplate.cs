using System.Collections.Immutable;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace FrameworkOnCore.Analysis;

/// <summary>
/// What of a DLL Visual Basic's My template alone references (BinaryScanner leaves it out). The compiler puts the My
/// namespace's types in every Visual Basic assembly of its MyType (a class library's default is Windows: MyApplication on
/// ApplicationServices.ApplicationBase, MyComputer on Devices.Computer, MyUser on ApplicationServices.User; Web: ServerComputer,
/// WebUser, AspLog, HttpContext.Current), marked GeneratedCode("MyTemplate"). They are the compiler's, not the
/// application's: a DLL whose code never names My had them read as its references (Devices.Computer, WebUser "missing" on
/// .NET), while the sources' reading of the same code has none (the template is no source file of the project). A
/// reference the application's own code also makes (in its methods' IL, its signatures, its attributes) is kept.
/// </summary>
static class MyTemplate
{
    public static HashSet<EntityHandle> Only(PEReader pe, MetadataReader reader)
    {
        var my = new HashSet<TypeDefinitionHandle>();
        foreach (var handle in reader.TypeDefinitions)
            if (IsMy(reader, handle)) my.Add(handle);
        if (my.Count == 0) return [];
        var mine = new HashSet<EntityHandle>();
        var others = new HashSet<EntityHandle>();
        foreach (var handle in reader.TypeDefinitions) Collect(pe, reader, handle, my.Contains(handle) ? mine : others);
        // (the assembly's and the module's attributes are the application's)
        Attributes(reader, reader.GetAssemblyDefinition().GetCustomAttributes(), others);
        Attributes(reader, reader.GetModuleDefinition().GetCustomAttributes(), others);
        mine.ExceptWith(others);
        return mine;
    }

    // A type of the template, or nested in one.
    static bool IsMy(MetadataReader reader, TypeDefinitionHandle handle)
    {
        for (var type = handle; !type.IsNil; type = reader.GetTypeDefinition(type).GetDeclaringType())
            foreach (var attribute in reader.GetTypeDefinition(type).GetCustomAttributes().Select(reader.GetCustomAttribute))
            {
                if (attribute.Constructor.Kind != HandleKind.MemberReference) continue;
                var parent = reader.GetMemberReference((MemberReferenceHandle)attribute.Constructor).Parent;
                if (parent.Kind != HandleKind.TypeReference || reader.GetString(reader.GetTypeReference((TypeReferenceHandle)parent).Name) != "GeneratedCodeAttribute") continue;
                var value = reader.GetBlobReader(attribute.Value);
                try
                {
                    if (value.ReadUInt16() == 1 && value.ReadSerializedString() == "MyTemplate") return true;
                }
                catch (BadImageFormatException) { }
            }
        return false;
    }

    static void Collect(PEReader pe, MetadataReader reader, TypeDefinitionHandle handle, HashSet<EntityHandle> used)
    {
        var type = reader.GetTypeDefinition(handle);
        var signatures = new Recorder(reader, used);
        void Add(EntityHandle h) => signatures.Add(h);
        if (!type.BaseType.IsNil) Add(type.BaseType);
        foreach (var implementation in type.GetInterfaceImplementations()) Add(reader.GetInterfaceImplementation(implementation).Interface);
        Attributes(reader, type.GetCustomAttributes(), used);
        foreach (var field in type.GetFields().Select(reader.GetFieldDefinition))
        {
            signatures.Field(field.Signature);
            Attributes(reader, field.GetCustomAttributes(), used);
        }
        foreach (var property in type.GetProperties().Select(reader.GetPropertyDefinition))
        {
            signatures.Method(property.Signature);
            Attributes(reader, property.GetCustomAttributes(), used);
        }
        foreach (var @event in type.GetEvents().Select(reader.GetEventDefinition))
        {
            Add(@event.Type);
            Attributes(reader, @event.GetCustomAttributes(), used);
        }
        foreach (var method in type.GetMethods().Select(reader.GetMethodDefinition))
        {
            signatures.Method(method.Signature);
            Attributes(reader, method.GetCustomAttributes(), used);
            foreach (var parameter in method.GetParameters()) Attributes(reader, reader.GetParameter(parameter).GetCustomAttributes(), used);
            if (method.RelativeVirtualAddress == 0) continue;
            MethodBodyBlock body;
            try { body = pe.GetMethodBody(method.RelativeVirtualAddress); }
            catch (BadImageFormatException) { continue; }
            if (!body.LocalSignature.IsNil) signatures.Locals(reader.GetStandaloneSignature(body.LocalSignature).Signature);
            foreach (var region in body.ExceptionRegions) if (!region.CatchType.IsNil) Add(region.CatchType);
            foreach (var token in Tokens(body.GetILReader()))
            {
                var entity = MetadataTokens.EntityHandle(token);
                if (entity.Kind == HandleKind.StandaloneSignature) signatures.Method(reader.GetStandaloneSignature((StandaloneSignatureHandle)entity).Signature);
                else Add(entity);
            }
        }
    }

    static void Attributes(MetadataReader reader, CustomAttributeHandleCollection attributes, HashSet<EntityHandle> used)
    {
        var recorder = new Recorder(reader, used);
        foreach (var attribute in attributes) recorder.Add(reader.GetCustomAttribute(attribute).Constructor);
    }

    // The metadata tokens an IL body names (call, newobj, ldfld, ldtoken, box, castclass ...; not ldstr's strings).
    static IEnumerable<int> Tokens(BlobReader il)
    {
        var tokens = new List<int>();
        while (il.RemainingBytes > 0)
        {
            int code = il.ReadByte();
            if (code == 0xFE) code = 0xFE00 | il.ReadByte();
            var opcode = (ILOpCode)code;
            switch (opcode)
            {
                case ILOpCode.Ldstr:
                    il.ReadInt32();
                    break;
                case ILOpCode.Call or ILOpCode.Callvirt or ILOpCode.Newobj or ILOpCode.Jmp or ILOpCode.Ldftn or ILOpCode.Ldvirtftn or ILOpCode.Calli
                    or ILOpCode.Ldfld or ILOpCode.Ldflda or ILOpCode.Stfld or ILOpCode.Ldsfld or ILOpCode.Ldsflda or ILOpCode.Stsfld
                    or ILOpCode.Ldtoken or ILOpCode.Box or ILOpCode.Unbox or ILOpCode.Unbox_any or ILOpCode.Castclass or ILOpCode.Isinst
                    or ILOpCode.Newarr or ILOpCode.Ldelema or ILOpCode.Ldelem or ILOpCode.Stelem or ILOpCode.Initobj or ILOpCode.Constrained
                    or ILOpCode.Cpobj or ILOpCode.Ldobj or ILOpCode.Stobj or ILOpCode.Sizeof or ILOpCode.Mkrefany or ILOpCode.Refanyval:
                    tokens.Add(il.ReadInt32());
                    break;
                case ILOpCode.Switch:
                    var count = il.ReadInt32();
                    il.Offset += count * 4;
                    break;
                default:
                    il.Offset += Operand(opcode);
                    break;
            }
        }
        return tokens;
    }

    // The size of an operand that is no token.
    static int Operand(ILOpCode opcode) => opcode switch
    {
        ILOpCode.Ldarg_s or ILOpCode.Ldarga_s or ILOpCode.Starg_s or ILOpCode.Ldloc_s or ILOpCode.Ldloca_s or ILOpCode.Stloc_s or ILOpCode.Ldc_i4_s
            or ILOpCode.Unaligned or (ILOpCode)0xFE19 => 1,   // (0xFE19: no.)
        ILOpCode.Ldarg or ILOpCode.Ldarga or ILOpCode.Starg or ILOpCode.Ldloc or ILOpCode.Ldloca or ILOpCode.Stloc => 2,
        ILOpCode.Ldc_i4 or ILOpCode.Ldc_r4 => 4,
        ILOpCode.Ldc_i8 or ILOpCode.Ldc_r8 => 8,
        _ when opcode.IsBranch() => opcode.GetBranchOperandSize(),
        _ => 0,
    };

    // The type references and member references a handle is, or names (a member's type, a generic instance's arguments).
    sealed class Recorder(MetadataReader reader, HashSet<EntityHandle> used) : ISignatureTypeProvider<object?, object?>
    {
        SignatureDecoder<object?, object?> Decoder => new(this, reader, null);

        public void Add(EntityHandle handle)
        {
            if (handle.IsNil) return;
            switch (handle.Kind)
            {
                case HandleKind.TypeReference:
                    if (!used.Add(handle)) return;
                    var scope = reader.GetTypeReference((TypeReferenceHandle)handle).ResolutionScope;
                    if (scope.Kind == HandleKind.TypeReference) Add((TypeReferenceHandle)scope);
                    break;
                case HandleKind.TypeSpecification:
                    if (!used.Add(handle)) return;
                    Decode(reader.GetTypeSpecification((TypeSpecificationHandle)handle).Signature, b => Decoder.DecodeType(ref b));
                    break;
                case HandleKind.MemberReference:
                    if (!used.Add(handle)) return;
                    var member = reader.GetMemberReference((MemberReferenceHandle)handle);
                    Add(member.Parent);
                    if (member.GetKind() == MemberReferenceKind.Field) Field(member.Signature); else Method(member.Signature);
                    break;
                case HandleKind.MethodSpecification:
                    if (!used.Add(handle)) return;
                    var specification = reader.GetMethodSpecification((MethodSpecificationHandle)handle);
                    Add(specification.Method);
                    Decode(specification.Signature, b => Decoder.DecodeMethodSpecificationSignature(ref b));
                    break;
            }
        }

        public void Field(BlobHandle signature) => Decode(signature, b => Decoder.DecodeFieldSignature(ref b));
        public void Method(BlobHandle signature) => Decode(signature, b => Decoder.DecodeMethodSignature(ref b));
        public void Locals(BlobHandle signature) => Decode(signature, b => Decoder.DecodeLocalSignature(ref b));

        void Decode(BlobHandle signature, Action<BlobReader> decode)
        {
            if (signature.IsNil) return;
            try { decode(reader.GetBlobReader(signature)); }
            catch (BadImageFormatException) { }
        }

        public object? GetTypeFromReference(MetadataReader r, TypeReferenceHandle handle, byte rawTypeKind) { Add(handle); return null; }
        public object? GetTypeFromSpecification(MetadataReader r, object? context, TypeSpecificationHandle handle, byte rawTypeKind) { Add(handle); return null; }
        public object? GetTypeFromDefinition(MetadataReader r, TypeDefinitionHandle handle, byte rawTypeKind) => null;
        public object? GetPrimitiveType(PrimitiveTypeCode typeCode) => null;
        public object? GetSZArrayType(object? elementType) => null;
        public object? GetArrayType(object? elementType, ArrayShape shape) => null;
        public object? GetByReferenceType(object? elementType) => null;
        public object? GetPointerType(object? elementType) => null;
        public object? GetGenericInstantiation(object? genericType, ImmutableArray<object?> typeArguments) => null;
        public object? GetGenericTypeParameter(object? context, int index) => null;
        public object? GetGenericMethodParameter(object? context, int index) => null;
        public object? GetModifiedType(object? modifier, object? unmodifiedType, bool isRequired) => null;
        public object? GetPinnedType(object? elementType) => null;
        public object? GetFunctionPointerType(MethodSignature<object?> signature) => null;
    }
}
