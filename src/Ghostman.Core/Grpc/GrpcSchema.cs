using Ghostman.Core.Models;
using Google.Protobuf;
using Google.Protobuf.Reflection;
using Google.Protobuf.WellKnownTypes;
using Grpc.Core;
using Grpc.Reflection.V1Alpha;

namespace Ghostman.Core.Grpc;

/// <summary>
/// The services and methods a gRPC server offers, from a descriptor set (<c>protoc --descriptor_set_out</c>) or from
/// the server's reflection service (ADR 0080). No <c>.proto</c> text is parsed or compiled.
/// </summary>
public sealed class GrpcSchema
{
    /// <summary>The services, reflection's own left out, in the order their files came.</summary>
    public IReadOnlyList<ServiceDescriptor> Services { get; }

    GrpcSchema(IReadOnlyList<FileDescriptor> files) =>
        Services = files.SelectMany(f => f.Services).Where(s => !s.FullName.StartsWith("grpc.reflection.", StringComparison.Ordinal)).ToList();

    /// <summary>The method named <c>package.Service/Method</c>, or null.</summary>
    public MethodDescriptor? FindMethod(string fullName)
    {
        var slash = fullName.LastIndexOf('/');
        if (slash < 0) return null;
        return Services.FirstOrDefault(s => s.FullName == fullName[..slash])?.FindMethodByName(fullName[(slash + 1)..]);
    }

    /// <summary>A method's name as <see cref="FindMethod"/> takes it and <see cref="RequestDef.GrpcMethod"/> stores it.</summary>
    public static string NameOf(MethodDescriptor method) => $"{method.Service.FullName}/{method.Name}";

    /// <summary>Reads a descriptor set. Throws <see cref="FormatException"/> when it is not one or lacks a file it imports.</summary>
    public static GrpcSchema FromDescriptorSet(byte[] bytes)
    {
        FileDescriptorSet set;
        try { set = FileDescriptorSet.Parser.ParseFrom(bytes); }
        catch (InvalidProtocolBufferException e) { throw new FormatException($"Not a descriptor set: {e.Message}"); }
        return Build(set.File.Select(f => f.ToByteString()));
    }

    /// <summary>
    /// Asks the server at <paramref name="url"/> for its services by reflection (<c>grpc.reflection.v1</c>, then
    /// <c>v1alpha</c>). Throws <see cref="RpcException"/> when the server refuses, <see cref="FormatException"/> for a
    /// schema that does not build, and what <see cref="GrpcCaller.Start"/> throws for unusable settings.
    /// </summary>
    public static async Task<GrpcSchema> FromReflectionAsync(string url, IEnumerable<KeyValue> metadata, RequestSettings settings,
        CancellationToken ct = default)
    {
        var headers = GrpcCaller.ToMetadata(metadata);
        using var channel = GrpcCaller.CreateChannel(url, settings);
        var invoker = channel.CreateCallInvoker();
        try
        {
            try
            {
                return await ReflectAsync(invoker, "grpc.reflection.v1.ServerReflection", headers, ct);
            }
            catch (RpcException e) when (e.StatusCode == StatusCode.Unimplemented)
            {
                return await ReflectAsync(invoker, "grpc.reflection.v1alpha.ServerReflection", headers, ct);
            }
        }
        catch (InvalidProtocolBufferException e)
        {
            throw new FormatException($"The server's reflection answer could not be read: {e.Message}");
        }
    }

    // v1 and v1alpha messages are the same on the wire, so the v1alpha types serve both services.
    static readonly Marshaller<ServerReflectionRequest> RequestMarshaller = Marshallers.Create(m => m.ToByteArray(), ServerReflectionRequest.Parser.ParseFrom);
    static readonly Marshaller<ServerReflectionResponse> ResponseMarshaller = Marshallers.Create(m => m.ToByteArray(), ServerReflectionResponse.Parser.ParseFrom);

    static async Task<GrpcSchema> ReflectAsync(CallInvoker invoker, string service, Metadata headers, CancellationToken ct)
    {
        var method = new Method<ServerReflectionRequest, ServerReflectionResponse>(MethodType.DuplexStreaming, service,
            "ServerReflectionInfo", RequestMarshaller, ResponseMarshaller);
        using var call = invoker.AsyncDuplexStreamingCall(method, null, new CallOptions(headers, null, ct));

        async Task<ServerReflectionResponse> Ask(ServerReflectionRequest request)
        {
            await call.RequestStream.WriteAsync(request);
            if (!await call.ResponseStream.MoveNext(ct)) throw new RpcException(new Status(StatusCode.Internal, "The reflection service ended the call."));
            return call.ResponseStream.Current;
        }

        var files = new Dictionary<string, ByteString>();
        void Keep(ServerReflectionResponse response)
        {
            foreach (var bytes in response.FileDescriptorResponse?.FileDescriptorProto ?? [])
                files.TryAdd(FileDescriptorProto.Parser.ParseFrom(bytes).Name, bytes);
        }

        var listed = await Ask(new ServerReflectionRequest { ListServices = "" });
        if (listed.ErrorResponse is { } listError) throw new RpcException(new Status((StatusCode)listError.ErrorCode, listError.ErrorMessage));
        foreach (var name in listed.ListServicesResponse.Service.Select(s => s.Name).Where(n => !n.StartsWith("grpc.reflection.", StringComparison.Ordinal)))
            Keep(await Ask(new ServerReflectionRequest { FileContainingSymbol = name }));

        // Imports the server did not send with the files: ask for each by name; a well-known type it lacks is filled in by Build.
        var asked = new HashSet<string>();
        while (files.Values.SelectMany(b => FileDescriptorProto.Parser.ParseFrom(b).Dependency).FirstOrDefault(d => !files.ContainsKey(d) && asked.Add(d)) is { } missing)
            Keep(await Ask(new ServerReflectionRequest { FileByFilename = missing }));

        await call.RequestStream.CompleteAsync();
        return Build(files.Values);
    }

    /// <summary>The well-known types compiled into Google.Protobuf, by file name, for imports a schema does not carry.</summary>
    static readonly Dictionary<string, FileDescriptor> WellKnownFiles = new[]
    {
        Timestamp.Descriptor.File, Duration.Descriptor.File, Struct.Descriptor.File, FieldMask.Descriptor.File,
        Empty.Descriptor.File, StringValue.Descriptor.File, Any.Descriptor.File, DescriptorReflection.Descriptor,
    }.ToDictionary(f => f.Name);

    /// <summary>Builds descriptors from serialized files in any order, adding well-known imports that are missing.</summary>
    static GrpcSchema Build(IEnumerable<ByteString> serialized)
    {
        var byName = new Dictionary<string, (FileDescriptorProto Proto, ByteString Bytes)>();
        try
        {
            foreach (var bytes in serialized)
            {
                var proto = FileDescriptorProto.Parser.ParseFrom(bytes);
                byName.TryAdd(proto.Name, (proto, bytes));
            }
        }
        catch (InvalidProtocolBufferException e) { throw new FormatException($"A schema file could not be read: {e.Message}"); }

        // Dependencies first, as FileDescriptor.BuildFromByteStrings needs them.
        var ordered = new List<ByteString>();
        var state = new Dictionary<string, bool>();   // false = being visited, true = done
        void Visit(string name)
        {
            if (state.TryGetValue(name, out var done))
            {
                if (!done) throw new FormatException($"The schema imports itself in a loop through {name}.");
                return;
            }
            state[name] = false;
            if (!byName.TryGetValue(name, out var file))
            {
                if (!WellKnownFiles.TryGetValue(name, out var known)) throw new FormatException($"The schema imports {name}, which it does not include.");
                file = (FileDescriptorProto.Parser.ParseFrom(known.SerializedData), known.SerializedData);
            }
            foreach (var dependency in file.Proto.Dependency) Visit(dependency);
            state[name] = true;
            ordered.Add(file.Bytes);
        }
        foreach (var name in byName.Keys.ToList()) Visit(name);

        try { return new GrpcSchema(FileDescriptor.BuildFromByteStrings(ordered)); }
        catch (Exception e) when (e is DescriptorValidationException or ArgumentException or InvalidProtocolBufferException)
        {
            throw new FormatException($"The schema is not valid: {e.Message}");
        }
    }
}
