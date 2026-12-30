using Nebra.Compiler.Passes;
using Nebra.Configuration;
using Nebra.IR;
using Nebra.LPS;

namespace Nebra.Compiler;

/// <summary>
/// The files a project is compiled from. What its <c>annotations</c> name runs inside of the
/// compiler and is no source of the project, also where it lies in the source directory. A source
/// that imports a helper module of the annotations still brings it into the build.
/// </summary>
public static class ProjectSources
{
    /// <summary>The full paths of the sources below <paramref name="directory"/>, without declaration files and what <c>[assets]</c> copied there.</summary>
    /// <exception cref="UnauthorizedAccessException">A directory may not be read.</exception>
    public static IEnumerable<string> In(Config config, string directory)
    {
        return ProjectFiles.Files(Path.GetFullPath(directory), "*.neb", mustBeReadable: true)
            .Where(file => !PreparsedFile.IsDeclarationPath(file) && !IsForAnnotations(config, config.ProjectRoot, file) && !AssetCopies.Include(config, config.ProjectRoot, file));
    }

    /// <summary>Whether files of annotations lie in <paramref name="directory"/>, all there is to build in a package that only brings annotations.</summary>
    public static bool HoldsAnnotations(Config config, string directory)
    {
        return ProjectFiles.Files(Path.GetFullPath(directory), "*.neb").Any(file => !PreparsedFile.IsDeclarationPath(file) && IsForAnnotations(config, config.ProjectRoot, file));
    }

    /// <summary>
    /// Whether <paramref name="file"/> belongs to the annotations of the project in <paramref name="projectRoot"/>:
    /// an entry of <c>annotations</c> names it or a directory it lies in. A directory that holds the
    /// sources as well is mixed, there only the files that read like an annotation count.
    /// </summary>
    public static bool IsForAnnotations(Config config, string projectRoot, string file)
    {
        var source = Path.Combine(projectRoot, config.Source);
        return config.Annotations.Select(entry => Path.Combine(projectRoot, entry))
            .Any(entry => SourcePaths.IsInside(file, entry) && (!SourcePaths.IsInside(source, entry) || ResolveAnnotationsPass.LooksLikeAnnotationFile(file, isOwn: false)));
    }
}
