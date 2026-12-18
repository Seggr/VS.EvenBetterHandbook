using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using Xunit;

namespace EvenBetterHandbook.Tests.Search;

/// <summary>
/// Vintage Story 1.22 calls <c>Assembly.GetTypes()</c> on a mod dll (ModContainer.GetModSystems) BEFORE any mod code runs, so before
/// the module initializer installs the embedded-dependency resolver. Every type in EvenBetterHandbook.dll must therefore load with
/// only the game's own assemblies resolvable: no type may derive from, implement, or be constrained by a Lucene.NET / J2N /
/// Microsoft.Extensions.* type. Regression guard for the 0.1.0 deploy failure (HandbookIndex+KeyCollector implemented Lucene's
/// ICollector, the scan threw ReflectionTypeLoadException and the mod never loaded).
/// </summary>
public sealed class TypeScanTests
{
    /// <summary>Assemblies only the embedded resolver provides (simple-name prefixes, ordinal).</summary>
    private static readonly string[] EmbeddedOnlyPrefixes = { "Lucene.Net", "J2N", "Microsoft.Extensions." };

    /// <summary>
    /// The game's scan, reproduced in a CHILD process by Probes/TypeScanProbe.ps1: the built dll copied alone into an empty folder,
    /// loaded with Assembly.LoadFrom, only the game folders resolvable, GetTypes() before any mod type is touched; then the ModSystem
    /// is instantiated and asked ShouldLoad / ExecuteOrder like the game does. (In the test host Lucene.NET is a trusted platform
    /// assembly, so the scan can only fail in a fresh process.)
    /// </summary>
    [PwshFact]
    public void GameTypeScanLoadsEveryModTypeBeforeTheResolverIsInstalled()
    {
        string mod = ModAssembly.FindModAssembly();
        string script = Path.Combine(AppContext.BaseDirectory, "Probes", "TypeScanProbe.ps1");
        Assert.True(File.Exists(script), $"Probe script not copied to the test output: {script}");
        string work = Path.Combine(Path.GetTempPath(), "evenbetterhandbook-typescan-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new ProcessStartInfo(PwshFactAttribute.PwshPath!)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            foreach (string arg in new[] { "-NoProfile", "-NonInteractive", "-File", script, "-ModDll", mod, "-GameDir", ModAssembly.GameDir, "-WorkDir", work })
            {
                start.ArgumentList.Add(arg);
            }
            // Write-Host colours would put ANSI escapes into the captured output.
            start.Environment["NO_COLOR"] = "1";
            using Process process = Process.Start(start)!;
            var stdout = process.StandardOutput.ReadToEndAsync();
            var stderr = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(TimeSpan.FromMinutes(2)))
            {
                process.Kill(entireProcessTree: true);
                Assert.Fail("The type-scan probe (pwsh) did not finish within 2 minutes.");
            }
            process.WaitForExit();
            string output = (stdout.Result + Environment.NewLine + stderr.Result).Trim();
            Assert.True(process.ExitCode == 0 && output.Contains("PROBE PASS", StringComparison.Ordinal),
                $"The game's type scan fails on {mod} (probe exit {process.ExitCode}):{Environment.NewLine}{output}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(work))
                {
                    Directory.Delete(work, recursive: true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>
    /// Fast in-process guard (metadata only, nothing is loaded): no type definition's base type, interfaces or generic parameter
    /// constraints - including generic arguments inside them - come from an assembly only the embedded resolver provides.
    /// </summary>
    [Fact]
    public void NoModTypeDerivesFromOrImplementsAnEmbeddedDependencyType()
    {
        string mod = ModAssembly.FindModAssembly();
        List<string> offenders = EmbeddedTypeReferencesInSignatures(mod);
        Assert.True(offenders.Count == 0,
            "Types the game cannot load before the embedded resolver exists (Assembly.GetTypes() would throw):" + Environment.NewLine
            + string.Join(Environment.NewLine, offenders));
    }

    /// <summary>"Type: base|interface|constraint Assembly!Type" for every load-time reference into an embedded-only assembly.</summary>
    internal static List<string> EmbeddedTypeReferencesInSignatures(string path)
    {
        using FileStream stream = File.OpenRead(path);
        using var pe = new PEReader(stream);
        MetadataReader md = pe.GetMetadataReader();
        var provider = new AssemblyNamesProvider(md);
        var offenders = new List<string>();

        void Check(string owner, string role, EntityHandle handle)
        {
            if (handle.IsNil)
            {
                return;
            }
            foreach (string reference in provider.Resolve(handle))
            {
                string assembly = reference.Substring(0, reference.IndexOf('!'));
                if (EmbeddedOnlyPrefixes.Any(p => assembly.StartsWith(p, StringComparison.Ordinal)))
                {
                    offenders.Add($"{owner}: {role} {reference}");
                }
            }
        }

        foreach (TypeDefinitionHandle handle in md.TypeDefinitions)
        {
            TypeDefinition type = md.GetTypeDefinition(handle);
            string owner = provider.DefinitionName(handle);
            Check(owner, "base", type.BaseType);
            foreach (InterfaceImplementationHandle impl in type.GetInterfaceImplementations())
            {
                Check(owner, "interface", md.GetInterfaceImplementation(impl).Interface);
            }
            foreach (GenericParameterHandle gp in type.GetGenericParameters())
            {
                foreach (GenericParameterConstraintHandle c in md.GetGenericParameter(gp).GetConstraints())
                {
                    Check(owner, "constraint", md.GetGenericParameterConstraint(c).Type);
                }
            }
        }
        return offenders;
    }

    /// <summary>Decodes a type handle (definition, reference or specification) into the "Assembly!Type" names it mentions.</summary>
    private sealed class AssemblyNamesProvider : ISignatureTypeProvider<ImmutableArray<string>, object?>
    {
        private readonly MetadataReader md;
        private readonly string self;

        public AssemblyNamesProvider(MetadataReader md)
        {
            this.md = md;
            self = md.GetString(md.GetAssemblyDefinition().Name);
        }

        public ImmutableArray<string> Resolve(EntityHandle handle) => handle.Kind switch
        {
            HandleKind.TypeDefinition => GetTypeFromDefinition(md, (TypeDefinitionHandle)handle, 0),
            HandleKind.TypeReference => GetTypeFromReference(md, (TypeReferenceHandle)handle, 0),
            HandleKind.TypeSpecification => GetTypeFromSpecification(md, null, (TypeSpecificationHandle)handle, 0),
            _ => ImmutableArray<string>.Empty,
        };

        public string DefinitionName(TypeDefinitionHandle handle)
        {
            TypeDefinition type = md.GetTypeDefinition(handle);
            string name = md.GetString(type.Name);
            TypeDefinitionHandle declaring = type.GetDeclaringType();
            if (!declaring.IsNil)
            {
                return DefinitionName(declaring) + "+" + name;
            }
            string ns = md.GetString(type.Namespace);
            return ns.Length == 0 ? name : ns + "." + name;
        }

        private (string Assembly, string Name) ReferenceName(TypeReferenceHandle handle)
        {
            TypeReference type = md.GetTypeReference(handle);
            string name = md.GetString(type.Name);
            EntityHandle scope = type.ResolutionScope;
            if (scope.Kind == HandleKind.TypeReference)
            {
                (string assembly, string outer) = ReferenceName((TypeReferenceHandle)scope);
                return (assembly, outer + "+" + name);
            }
            string ns = md.GetString(type.Namespace);
            string full = ns.Length == 0 ? name : ns + "." + name;
            return scope.Kind == HandleKind.AssemblyReference
                ? (md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name), full)
                : (self, full);
        }

        public ImmutableArray<string> GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) =>
            ImmutableArray.Create(self + "!" + DefinitionName(handle));

        public ImmutableArray<string> GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind)
        {
            (string assembly, string name) = ReferenceName(handle);
            return ImmutableArray.Create(assembly + "!" + name);
        }

        public ImmutableArray<string> GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) =>
            reader.GetTypeSpecification(handle).DecodeSignature(this, genericContext);

        public ImmutableArray<string> GetGenericInstantiation(ImmutableArray<string> genericType, ImmutableArray<ImmutableArray<string>> typeArguments) =>
            genericType.AddRange(typeArguments.SelectMany(a => a));

        public ImmutableArray<string> GetArrayType(ImmutableArray<string> elementType, ArrayShape shape) => elementType;

        public ImmutableArray<string> GetSZArrayType(ImmutableArray<string> elementType) => elementType;

        public ImmutableArray<string> GetByReferenceType(ImmutableArray<string> elementType) => elementType;

        public ImmutableArray<string> GetPointerType(ImmutableArray<string> elementType) => elementType;

        public ImmutableArray<string> GetPinnedType(ImmutableArray<string> elementType) => elementType;

        public ImmutableArray<string> GetModifiedType(ImmutableArray<string> modifier, ImmutableArray<string> unmodifiedType, bool isRequired) =>
            modifier.AddRange(unmodifiedType);

        public ImmutableArray<string> GetFunctionPointerType(MethodSignature<ImmutableArray<string>> signature) =>
            signature.ReturnType.AddRange(signature.ParameterTypes.SelectMany(p => p));

        public ImmutableArray<string> GetGenericMethodParameter(object? genericContext, int index) => ImmutableArray<string>.Empty;

        public ImmutableArray<string> GetGenericTypeParameter(object? genericContext, int index) => ImmutableArray<string>.Empty;

        public ImmutableArray<string> GetPrimitiveType(PrimitiveTypeCode typeCode) => ImmutableArray<string>.Empty;
    }
}
