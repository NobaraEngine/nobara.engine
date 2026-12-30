// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

namespace Nobara.Cli;

/// <summary>The codes of the problems that the tool finds itself; the others come from the resource compiler.</summary>
internal static class CliCodes
{
    /// <summary>A target is for a platform that this version does not build.</summary>
    public const string Platform = "NCLI001";

    /// <summary>Two modules need versions of a library that no single version satisfies.</summary>
    public const string LibraryVersion = "NCLI002";

    /// <summary>A module folder has no project file named after the module.</summary>
    public const string ProjectFile = "NCLI003";

    /// <summary>The module packages cannot be restored.</summary>
    public const string Restore = "NCLI004";

    /// <summary>A scenario file cannot be read or is not valid.</summary>
    public const string Scenario = "NCLI005";

    /// <summary>A folder that <c>repository.nobara</c> names is missing, or is not the clone it should be.</summary>
    public const string Clone = "NCLI006";

    /// <summary>A module of a module repository depends on a module that none of its clones provides.</summary>
    public const string UnknownModule = "NCLI007";

    /// <summary>The same sources would be built from two clones.</summary>
    public const string OtherClone = "NCLI008";

    /// <summary>A module of a module repository needs an override that the game does not have.</summary>
    public const string MissingOverride = "NCLI009";
}
