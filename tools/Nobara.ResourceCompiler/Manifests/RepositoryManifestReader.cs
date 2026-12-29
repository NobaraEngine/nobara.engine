// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Nobara.ResourceCompiler.Manifests;

/// <summary>Reads and validates <c>repository.nobara</c>.</summary>
public static class RepositoryManifestReader
{
    // The name is the file name of the solution and a folder of other solutions.
    private static readonly Regex RepositoryName = new(@"^[A-Za-z0-9]([A-Za-z0-9 ._-]*[A-Za-z0-9_-])?$", RegexOptions.CultureInvariant);

    /// <summary>Reads a repository file.</summary>
    /// <param name="text">The content of the file.</param>
    /// <param name="file">The path of the file, used in diagnostics.</param>
    /// <param name="diagnostics">Receives the problems found.</param>
    /// <returns>The manifest, or <see langword="null"/> when an error was found.</returns>
    public static RepositoryManifest? Read(string text, string file, DiagnosticBag diagnostics)
    {
        var xml = new ManifestXml(file, diagnostics);
        int errors = diagnostics.ErrorCount;
        XElement? root = xml.Root(text, "NobaraRepository");
        if (root is null)
        {
            return null;
        }

        xml.Allow(root, ["format"], ["Name", "Engine", "Repository"]);

        string? name = xml.ChildText(root, "Name", required: true);
        if (name is not null && !RepositoryName.IsMatch(name))
        {
            xml.Error(ManifestCodes.InvalidIdentifier, $"'{name}' is not a repository name: letters, digits, spaces, dots, dashes, and underscores, starting with a letter or a digit", root.Element("Name")!);
        }

        XElement? engine = xml.Single(root, "Engine", required: true);
        RepositoryClone? engineClone = engine is null ? null : ReadClone(xml, engine);

        var repositories = new List<RepositoryClone>();
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (XElement element in root.Elements("Repository"))
        {
            if (ReadClone(xml, element) is not RepositoryClone clone)
            {
                continue;
            }

            if (!paths.Add(clone.Path))
            {
                xml.Error(ManifestCodes.Duplicate, $"the repository '{clone.Path}' is listed twice", element);
                continue;
            }

            repositories.Add(clone);
        }

        return diagnostics.ErrorCount != errors
            ? null
            : new RepositoryManifest { File = file, Name = name!, Engine = engineClone!, Repositories = repositories };
    }

    private static RepositoryClone? ReadClone(ManifestXml xml, XElement element)
    {
        xml.Allow(element, ["path"], []);
        string? path = xml.Attribute(element, "path", required: true);
        return path is null ? null : new RepositoryClone { Path = ProjectManifestReader.NormalizePath(path), Location = xml.At(element) };
    }
}
