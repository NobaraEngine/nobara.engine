// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

using Example.Ticker.Schemas;
using Google.Protobuf;
using Xunit;

namespace Example.Ticker.Tests;

/// <summary>The unit tests of the ticker, which <c>nobara test</c> runs before the scenarios.</summary>
public sealed class TuningTests
{
    [Fact]
    public void Keeps_its_values_once_compiled()
    {
        var tuning = new Tuning { Speed = 3, StopAfterTicks = 5 };

        Assert.Equal(tuning, Tuning.Parser.ParseFrom(tuning.ToByteArray()));
    }
}
