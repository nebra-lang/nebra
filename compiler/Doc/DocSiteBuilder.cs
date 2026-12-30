using Nebra.Compiler;
using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.Diagnostics;
using Nebra.IR;
using Nebra.LPS;

namespace Nebra.Doc;

/// <summary>
/// Compiles the sources of a project so that doc comments and inferred types are known, and
/// produces the format-agnostic <see cref="DocSite"/> model that the Markdown and HTML renderers
/// consume.
/// </summary>
public static class DocSiteBuilder
{
    /// <summary>
    /// Builds the site of the project in <paramref name="projectRoot"/>, or returns null when it
    /// has errors. <paramref name="diagnostics"/> receives what the compiler reported.
    /// </summary>
    public static DocSite? Build(Config config, string projectRoot, out IReadOnlyList<Diagnostic> diagnostics)
    {
        var sourceDirectory = Path.GetFullPath(Path.Combine(projectRoot, config.Source));
        var compiler = new NebraCompiler { Config = SourceConfig(config) };
        foreach (var file in SourceFiles(config, sourceDirectory)) compiler.AddSource(file);

        var succeeded = compiler.Compile();
        diagnostics = compiler.Diagnostics.Diagnostics;
        if (!succeeded) return null;

        var site = new DocSite { ProjectName = config.Name ?? "nebra project", ProjectVersion = config.Version };
        var exports = new DocExports(compiler.AllPackages);
        foreach (var (package, file) in FilesOnce(compiler).Where(source => IsInside(source.File.Filename, sourceDirectory)))
        {
            site.Modules.AddRange(BuildModules(exports, package, file, sourceDirectory).Where(module => module.Symbols.Count > 0 || module.Doc != null));
        }

        site.Modules.Sort((left, right) => string.CompareOrdinal(left.Name, right.Name));
        return site;
    }

    /// <summary>The files a project is documented from: its sources, or the declarations of a types-only package.</summary>
    public static IReadOnlyList<string> SourceFiles(Config config, string sourceDirectory)
    {
        if (!Directory.Exists(sourceDirectory)) return [];

        var files = config.TypesOnly ? ProjectFiles.Files(sourceDirectory, "*.d.neb", mustBeReadable: true) : ProjectSources.In(config, sourceDirectory);
        return files
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The configuration without the settings that change what is written in the sources.</summary>
    private static Config SourceConfig(Config config)
    {
        var copy = config.Clone();
        copy.GenerateDeclarations = false;
        copy.Minify = false;
        copy.Mangle = new MangleSection();
        copy.Code = config.Code.Copy();
        copy.Code.StripUnused = false;
        return copy;
    }

    /// <summary>Every file of a build once, as a declaration file is part of every package that imports it.</summary>
    private static IEnumerable<(PackageContext Package, PreparsedFile File)> FilesOnce(NebraCompiler compiler) => compiler.Packages
        .SelectMany(package => package.Value.Files.Select(file => (Package: package.Value, File: file, IsOwn: file.Filename == package.Key)))
        .GroupBy(source => source.File.Filename)
        .Select(sources => sources.OrderByDescending(source => source.IsOwn).First())
        .Select(source => (source.Package, source.File));

    private static bool IsInside(string? file, string directory)
    {
        return !string.IsNullOrEmpty(file) && SourcePaths.IsInside(file, directory);
    }

    #region Modules

    /// <summary>
    /// The module <paramref name="file"/> is, or for a declaration file every module it declares
    /// and one with its globals.
    /// </summary>
    private static IEnumerable<DocModule> BuildModules(DocExports exports, PackageContext package, PreparsedFile file, string sourceDirectory)
    {
        var path = Path.GetRelativePath(sourceDirectory, file.Filename!).Replace('\\', '/');
        if (!file.IsDeclarationFile)
        {
            var name = path[..^".neb".Length];
            yield return Module(name, exports.OfSource(package, file, name));
            yield break;
        }

        yield return Module(path[..^".d.neb".Length], exports.OfDeclarationFile(package, file));
        foreach (var declared in file.Hir.Body.OfType<DeclareModuleDecl>())
        {
            yield return new DocModule
            {
                Name = declared.ModuleName.Name,
                FilePath = file.Filename!,
                Doc = declared.Doc,
                Symbols = Symbols(exports.OfModule(package, declared)),
            };
        }

        DocModule Module(string name, IEnumerable<DocExport> exported) => new()
        {
            Name = name,
            FilePath = file.Filename!,
            Doc = file.Hir.Doc,
            Symbols = Symbols(exported),
        };
    }

    private static List<DocSymbol> Symbols(IEnumerable<DocExport> exports) => exports.SelectMany(export => new SymbolWriter(new DocSignatures(export.Package)).Exported(export)).ToList();

    #endregion

    /// <summary>Turns declarations into the symbols of a page.</summary>
    private sealed class SymbolWriter(DocSignatures signatures)
    {
        public IEnumerable<DocSymbol> Exported(DocExport export) => export switch
        {
            ExportedDeclaration declared => Declared(declared),
            ExportedValue value => [Value(value)],
            _ => [],
        };

        private DocSymbol Value(ExportedValue exported)
        {
            if (exported.Value is not FunctionDefExpr function) return Variable(exported.Name, signatures.OfType(exported.Type), exported.Doc);

            var inferred = signatures.TypeOf(exported.Type) as FunctionType;
            return Function(exported.Name, inferred, function.IsAsync, function.TypeParams, function.Parameters, function.ReturnType, exported.Doc);
        }

        private IEnumerable<DocSymbol> Declared(ExportedDeclaration exported)
        {
            var alias = exported.Alias;
            switch (exported.Declaration)
            {
                case FunctionDecl function:
                    return [Function(alias ?? Name(function.NamePath, function.MethodName), function.Signature ?? signatures.TypeOf(function.NamePath[0]) as FunctionType, function.IsAsync, function.TypeParams, function.Parameters, function.ReturnType, function.Doc)];
                case LocalFunctionDecl function:
                    return [Function(alias ?? function.Name.Name, signatures.TypeOf(function.Name) as FunctionType, function.IsAsync, function.TypeParams, function.Parameters, function.ReturnType, function.Doc)];
                case DeclareFunctionDecl function:
                    return [Function(alias ?? Name(function.NamePath, function.MethodName), signatures.TypeOf(function.NamePath[0]) as FunctionType, function.IsAsync, function.TypeParams, function.Parameters, function.ReturnType, function.Doc)];
                case LocalDecl local:
                    return local.Variables.Where(variable => exported.Only == null || variable.Name.Name == exported.Only)
                        .Select(variable => Variable(alias ?? variable.Name.Name, signatures.OfSymbol(variable.Name), local.Doc));
                case DeclareVariableDecl variable:
                    return [Variable(alias ?? variable.Name.Name, signatures.OfSymbol(variable.Name), variable.Doc)];
                case EnumDecl enumeration:
                    return [Enumeration(enumeration, alias ?? enumeration.Name.Name)];
                case ClassDecl type:
                    return [Class(type, alias ?? type.Name.Name)];
                case InterfaceDecl type:
                    return [Interface(type, alias ?? type.Name.Name)];
                case ExtendDecl extension:
                    return [Extension(extension)];
                default:
                    return [];
            }
        }

        private static string Name(List<NameRef> path, NameRef? method)
        {
            return string.Join(".", path.Select(part => part.Name)) + (method == null ? "" : ":" + method.Name);
        }

        private DocSymbol Function(string name, FunctionType? inferred, bool isAsync, List<TypeParamDef> typeParameters, List<Parameter> parameters, TypeRef? returnType, DocComment? doc)
        {
            var returned = signatures.OfReturn(returnType, inferred);
            return new DocSymbol
            {
                Name = name,
                Kind = DocSymbolKind.Function,
                Signature = $"{(isAsync ? "async " : "")}function {name}{signatures.TypeParameters(typeParameters)}({signatures.Parameters(parameters)}): {returned}",
                Doc = Typed(doc, parameters, returned),
            };
        }

        private static DocSymbol Variable(string name, string type, DocComment? doc) => new()
        {
            Name = name,
            Kind = DocSymbolKind.Variable,
            Signature = $"{name}: {type}",
            Doc = doc,
        };

        private DocSymbol Enumeration(EnumDecl enumeration, string name)
        {
            var values = (signatures.TypeOf(enumeration.Name) as EnumType)?.Members.DistinctBy(member => member.Name).ToDictionary(member => member.Name, member => member.Value);
            return new DocSymbol
            {
                Name = name,
                Kind = DocSymbolKind.Enum,
                Signature = $"enum {name}",
                Doc = enumeration.Doc,
                Members = enumeration.Members.Select(member => new DocMember
                {
                    Name = member.Name.Name,
                    Kind = DocMemberKind.EnumMember,
                    Signature = member.Name.Name + (Literal(values?.GetValueOrDefault(member.Name.Name)) is { } value ? " = " + value : ""),
                    Doc = member.Doc,
                }).ToList(),
            };
        }

        private static string? Literal(object? value) => value switch
        {
            null => null,
            string text => LuaString.Quote(text),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture),
        };

        private DocSymbol Class(ClassDecl declaration, string name)
        {
            var type = signatures.TypeOf(declaration.Name) as ClassType;
            var modifiers = (declaration.IsAbstract ? "abstract " : "") + (declaration.IsSealed ? "sealed " : "");
            return new DocSymbol
            {
                Name = name,
                Kind = DocSymbolKind.Class,
                Signature = $"{modifiers}class {name}{signatures.TypeParameters(declaration.TypeParams)}",
                Doc = declaration.Doc,
                BaseTypes = declaration.BaseClass == null ? [] : [type?.BaseClass == null ? declaration.BaseClass.Name : signatures.OfType(type.BaseClass)],
                Implements = type?.Interfaces.Count == declaration.Interfaces.Count
                    ? type.Interfaces.Select(signatures.OfType).ToList()
                    : declaration.Interfaces.Select(name => name.Name).ToList(),
                Members =
                [
                    .. declaration.Fields.Where(field => !field.IsLocal).Select(field => Field(field, type)),
                    .. declaration.Constructors.Where(constructor => !constructor.IsLocal).Select(Constructor),
                    .. declaration.Methods.Where(method => !method.IsLocal).Select(method => Method(method, type)),
                    .. declaration.Accessors.Select(accessor => Accessor(accessor, type)),
                ],
            };
        }

        private DocMember Field(ClassFieldNode field, ClassType? type) => new()
        {
            Name = field.Name.Name,
            Kind = DocMemberKind.Field,
            Signature = $"{(field.IsProtected ? "protected " : "")}{(field.IsStatic ? "static " : "")}{field.Name.Name}: "
                + signatures.OfMember(field.TypeAnnotation, InferredField(field.Name, type)),
            Doc = field.Doc,
        };

        private IR.Type? InferredField(NameRef name, ClassType? type)
        {
            return type?.InstanceFields.GetValueOrDefault(name.Name)?.Type ?? signatures.TypeOf(name);
        }

        private DocMember Constructor(ClassConstructorNode constructor) => new()
        {
            Name = "constructor",
            Kind = DocMemberKind.Constructor,
            Signature = $"constructor({signatures.Parameters(constructor.Parameters)})",
            Doc = Typed(constructor.Doc, constructor.Parameters, null),
        };

        private DocMember Method(ClassMethodNode method, ClassType? type)
        {
            var modifiers = string.Concat(
                method.IsProtected ? "protected " : "", method.IsStatic ? "static " : "", method.IsOverride ? "override " : "",
                method.IsAbstract ? "abstract " : "", method.IsAsync ? "async " : "");
            var inferred = (method.IsStatic ? type?.StaticMethods : type?.Methods)?.GetValueOrDefault(method.Name.Name);
            var name = method.OperatorSymbol ?? method.Name.Name;
            return Callable(name, method.IsOperator ? DocMemberKind.Operator : DocMemberKind.Method, modifiers + (method.IsOperator ? "operator" : "function"),
                method.TypeParams, method.Parameters, signatures.OfReturn(method.ReturnType, inferred), method.Doc);
        }

        private DocMember Accessor(ClassAccessorNode accessor, ClassType? type)
        {
            var isGetter = accessor.Kind == AccessorKind.Getter;
            var returned = isGetter ? signatures.OfReturn(accessor.ReturnType, type?.Getters.GetValueOrDefault(accessor.Name.Name)) : null;
            return Callable(accessor.Name.Name, DocMemberKind.Accessor, (accessor.IsOverride ? "override " : "") + (isGetter ? "get" : "set"),
                [], accessor.Parameters, returned, accessor.Doc);
        }

        private DocSymbol Interface(InterfaceDecl declaration, string name)
        {
            var type = signatures.TypeOf(declaration.Name) as InterfaceType;
            return new DocSymbol
            {
                Name = name,
                Kind = DocSymbolKind.Interface,
                Signature = $"{(declaration.IsContract ? "contract" : "interface")} {name}{signatures.TypeParameters(declaration.TypeParams)}",
                Doc = declaration.Doc,
                BaseTypes = type?.BaseInterfaces.Count == declaration.BaseInterfaces.Count
                    ? type.BaseInterfaces.Select(signatures.OfType).ToList()
                    : declaration.BaseInterfaces.Select(name => name.Name).ToList(),
                Members =
                [
                    .. declaration.Fields.Select(field => new DocMember
                    {
                        Name = field.Name.Name,
                        Kind = DocMemberKind.Field,
                        Signature = $"{IR.Type.FieldLabel(field.Name.Name)}: {signatures.OfMember(field.TypeAnnotation, null)}",
                        Doc = field.Doc,
                    }),
                    .. declaration.Methods.Select(method => Callable(method.Name.Name, DocMemberKind.Method,
                        (method.IsAsync ? "async " : "") + (method.IsMethod ? "method" : "function"), method.TypeParams, method.Parameters,
                        signatures.OfReturn(method.ReturnType, type?.Methods.GetValueOrDefault(method.Name.Name)), method.Doc)),
                ],
            };
        }

        private DocSymbol Extension(ExtendDecl extension) => new()
        {
            Name = signatures.OfType(extension.TargetType.ResolvedType),
            Kind = DocSymbolKind.Extension,
            Signature = $"extend {signatures.OfType(extension.TargetType.ResolvedType)}",
            Doc = extension.Doc,
            Members = extension.Methods.Select(ExtensionMember).ToList(),
        };

        private DocMember ExtensionMember(ExtensionMethodNode method)
        {
            var returned = signatures.OfReturn(method.ReturnType, method.Signature);
            var (kind, keyword, name) = method.Kind switch
            {
                ExtensionMemberKind.Getter => (DocMemberKind.Accessor, "get", method.Name.Name),
                ExtensionMemberKind.Operator => (DocMemberKind.Operator, "operator", InferTypesPass.OperatorSymbol(method.Name.Name)),
                _ => (DocMemberKind.Method, "function", method.Name.Name),
            };
            return Callable(name, kind, (method.IsAsync ? "async " : "") + keyword, method.TypeParams, method.Parameters, returned, method.Doc);
        }

        private DocMember Callable(string name, DocMemberKind kind, string keyword, List<TypeParamDef> typeParameters, List<Parameter> parameters, string? returned, DocComment? doc) => new()
        {
            Name = name,
            Kind = kind,
            Signature = $"{keyword} {name}{signatures.TypeParameters(typeParameters)}({signatures.Parameters(parameters)})" + (returned == null ? "" : ": " + returned),
            Doc = Typed(doc, parameters, returned),
        };

        private DocComment? Typed(DocComment? doc, List<Parameter> parameters, string? returned) => doc?.WithDeclaredTypes(
            name => parameters.FirstOrDefault(parameter => parameter.Name.Name == name) is { } declared ? signatures.OfParameter(declared) : null,
            returned);
    }
}
