using System;
using System.Collections.Generic;

namespace NINA.Plugin.OnStepXTools.Model {

    // Largest coefficient values that OnStepX accepts, from Align.bounds.h (hjd1964/OnStepX,
    // commit ac597194, in releases from 10.29a). A :SX0n command with a larger value is answered
    // with 0 and the old value stays in the model. Arcseconds, except the phases (degrees).
    public sealed class AlignmentModelLimits {
        public int Index    { get; init; } = 1296000;  // ax1Cor, ax2Cor: 360 degrees
        public int Polar    { get; init; } = 32768;    // altCor, azmCor
        public int Cone     { get; init; } = 16384;    // doCor
        public int Ortho    { get; init; } = 512;      // pdCor
        public int AxisFlex { get; init; } = 512;      // dfCor
        public int TubeFlex { get; init; } = 256;      // tfCor
        public int Harmonic { get; init; } = 16384;    // hca, dca
        public int PhaseDeg { get; init; } = 360;      // hcp, dcp

        public static AlignmentModelLimits OnStepX { get; } = new();

        // The limits for this firmware, or null when it has none or the version is not known.
        public static AlignmentModelLimits? For(FirmwareVersion? version) =>
            version != null && version.IsAtLeast(10, 29, 'a') ? OnStepX : null;

        // One entry per coefficient that OnStepX would refuse, for example "pdCor -586 (limit 512)".
        public IReadOnlyList<string> Violations(AlignmentModelCoefficients c) {
            var result = new List<string>();
            void Check(string name, int value, int limit) {
                if (Math.Abs((long)value) > limit) result.Add($"{name} {value} (limit {limit})");
            }
            Check("ax1Cor", c.Ax1Cor, Index);
            Check("ax2Cor", c.Ax2Cor, Index);
            Check("altCor", c.AltCor, Polar);
            Check("azmCor", c.AzmCor, Polar);
            Check("doCor",  c.DoCor,  Cone);
            Check("pdCor",  c.PdCor,  Ortho);
            Check("dfCor",  c.DfCor,  AxisFlex);
            Check("tfCor",  c.TfCor,  TubeFlex);
            Check("hcp",    c.Hcp,    PhaseDeg);
            Check("hca",    c.Hca,    Harmonic);
            Check("dcp",    c.Dcp,    PhaseDeg);
            Check("dca",    c.Dca,    Harmonic);
            return result;
        }
    }
}
