using System;
using System.Collections.Generic;
using System.Linq;
using NINA.Plugin.OnStepXTools.Model;
using NINA.Plugin.OnStepXTools.ModelManagement;
using Xunit;

namespace NINA.Plugin.OnStepXTools.Tests;

// The least squares solver against OnStepX 10.28t and later. The test data comes from a port of
// GeoAlign::mountToObservedPlace() (Align.hs.cpp), not from the solver's own linear formula, so
// these tests also show that the linear form is close enough to what the firmware does.
public class PointingModelSolverFirmwareTests {
    private static readonly AlignmentModelCoefficients Reference = new() {
        Ax1Cor = 120, Ax2Cor = -85, AltCor = 42, AzmCor = -37,
        DoCor = 28, PdCor = -19, DfCor = 17, TfCor = -11,
        Hcp = 35, Hca = 24, Dcp = -22, Dca = 60
    };

    [Theory]
    [InlineData(52.0)]
    [InlineData(-35.0)]
    public void Solve_AxisAngleFixed_RecoversCoefficientsFromFirmwareData(double siteLatitudeDeg) {
        var points = GridOfPoints(Reference, siteLatitudeDeg);

        var actual = PointingModelSolver.Solve(points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed);

        Assert.NotNull(actual);
        AssertNear(Reference, actual!, toleranceArcsec: 2, tolerancePhaseDeg: 3);
        Assert.True(Rms(points, actual, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed) < 1.0);
    }

    [Fact]
    public void EvaluateResidual_Legacy_DiffersFromTheFirmware_OnlyOnPierWest() {
        const double siteLatitudeDeg = 52.0;
        var points = GridOfPoints(Reference, siteLatitudeDeg);
        var east = points.Where(p => p.PierSide > 0).ToList();
        var west = points.Where(p => p.PierSide < 0).ToList();

        // The old form, cos(Dec + dcp) on both sides of the pier, with the true coefficients.
        Assert.True(Rms(east, Reference, siteLatitudeDeg, HarmonicTermConvention.PolarResidualLegacy) < 1.0);
        Assert.True(Rms(west, Reference, siteLatitudeDeg, HarmonicTermConvention.PolarResidualLegacy) > 50.0);
    }

    [Fact]
    public void EvaluateResidual_AxisAngleFixed_IsNearZero_ForFirmwareData() {
        const double siteLatitudeDeg = 52.0;
        foreach (var point in GridOfPoints(Reference, siteLatitudeDeg)) {
            var residual = PointingModelSolver.EvaluateResidual(
                point, Reference, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed);
            // Not exactly zero: the firmware evaluates the terms at the index-corrected axes.
            Assert.InRange(residual.ErrorRAArcsec, -0.5, 0.5);
            Assert.InRange(residual.ErrorDecArcsec, -0.5, 0.5);
        }
    }

    [Fact]
    public void Solve_WithLimits_KeepsEveryTermWithinTheOnStepXLimits() {
        const double siteLatitudeDeg = 52.0;
        var truth = new AlignmentModelCoefficients {
            Ax1Cor = 300, Ax2Cor = -150, AltCor = 90, AzmCor = -60,
            DoCor = 250, PdCor = -700, DfCor = 40, TfCor = -400,
            Hcp = 0, Hca = 0, Dcp = 0, Dca = 0
        };
        var points = GridOfPoints(truth, siteLatitudeDeg);

        var free = PointingModelSolver.Solve(points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed);
        Assert.NotNull(free);
        Assert.NotEmpty(AlignmentModelLimits.OnStepX.Violations(free!));

        var limited = new List<string>();
        var bounded = PointingModelSolver.Solve(
            points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed, AlignmentModelLimits.OnStepX, limited);

        Assert.NotNull(bounded);
        Assert.Empty(AlignmentModelLimits.OnStepX.Violations(bounded!));
        Assert.Contains("pdCor", limited);
        Assert.Contains("tfCor", limited);
        Assert.Equal(-512, bounded!.PdCor);
        Assert.Equal(-256, bounded.TfCor);
        // Worse than the free fit, but far better than no model.
        var none = new AlignmentModelCoefficients();
        Assert.True(Rms(points, bounded, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed) <
                    0.5 * Rms(points, none, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed));
    }

    [Fact]
    public void Solve_WithLimits_IsUnchanged_WhenTheFreeSolutionIsWithinTheLimits() {
        const double siteLatitudeDeg = 52.0;
        var points = GridOfPoints(Reference, siteLatitudeDeg);
        var limited = new List<string>();

        var free = PointingModelSolver.Solve(points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed);
        var bounded = PointingModelSolver.Solve(
            points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed, AlignmentModelLimits.OnStepX, limited);

        Assert.Empty(limited);
        AssertNear(free!, bounded!, toleranceArcsec: 0, tolerancePhaseDeg: 0);
    }

    [Fact]
    public void Solve_WithLimits_LeavesOutAHarmonicBeyondItsLimit_AndSolvesAgain() {
        const double siteLatitudeDeg = 52.0;
        var points = GridOfPoints(Reference, siteLatitudeDeg);   // hca 24, dca 60
        var tight = new AlignmentModelLimits { Harmonic = 40 };
        var limited = new List<string>();

        var bounded = PointingModelSolver.Solve(
            points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed, tight, limited);

        Assert.NotNull(bounded);
        Assert.Equal(new[] { "dca" }, limited);
        Assert.Equal(0, bounded!.Dca);
        Assert.InRange(bounded.Hca, 1, 40);
        Assert.Empty(tight.Violations(bounded));
        // Solved again without the Dec harmonic: not simply the free solution with dca set to 0.
        var free = PointingModelSolver.Solve(points, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed)!;
        var cut = new AlignmentModelCoefficients {
            Ax1Cor = free.Ax1Cor, Ax2Cor = free.Ax2Cor, AltCor = free.AltCor, AzmCor = free.AzmCor,
            DoCor = free.DoCor, PdCor = free.PdCor, DfCor = free.DfCor, TfCor = free.TfCor,
            Hcp = free.Hcp, Hca = free.Hca, Dcp = 0, Dca = 0
        };
        Assert.True(Rms(points, bounded, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed) <
                    Rms(points, cut, siteLatitudeDeg, HarmonicTermConvention.AxisAngleFixed));
    }

    [Theory]
    [InlineData("10.28s", false)]
    [InlineData("10.28x", false)]
    [InlineData("10.29a", true)]
    [InlineData("10.31b", true)]
    [InlineData("11.00a", true)]
    public void Limits_ApplyFromFirmware1029a(string version, bool expected) {
        var parsed = new FirmwareVersion {
            Major = int.Parse(version[..2]), Minor = int.Parse(version[3..5]), Patch = version[5]
        };
        Assert.Equal(expected, AlignmentModelLimits.For(parsed) != null);
        Assert.Null(AlignmentModelLimits.For(null));
    }

    [Fact]
    public void Limits_NameEveryRefusedCoefficient() {
        var violations = AlignmentModelLimits.OnStepX.Violations(new AlignmentModelCoefficients {
            AltCor = 32768, DoCor = -16385, PdCor = -586, DfCor = 512, TfCor = -463, Hca = 20000, Dcp = 361
        });

        Assert.Equal(5, violations.Count);
        Assert.Contains(violations, v => v.StartsWith("doCor -16385"));
        Assert.Contains(violations, v => v.StartsWith("pdCor -586"));
        Assert.Contains(violations, v => v.StartsWith("tfCor -463"));
        Assert.Contains(violations, v => v.StartsWith("hca 20000"));
        Assert.Contains(violations, v => v.StartsWith("dcp 361"));
    }

    [Fact]
    public void Limits_CoverAllTwelveCoefficients() {
        var limits = AlignmentModelLimits.OnStepX;
        var atTheLimit = new AlignmentModelCoefficients {
            Ax1Cor = 1296000, Ax2Cor = -1296000, AltCor = 32768, AzmCor = -32768,
            DoCor = 16384, PdCor = -512, DfCor = 512, TfCor = -256,
            Hcp = 360, Hca = 16384, Dcp = -360, Dca = 16384
        };
        var beyond = new AlignmentModelCoefficients {
            Ax1Cor = 1296001, Ax2Cor = -1296001, AltCor = 32769, AzmCor = -32769,
            DoCor = 16385, PdCor = -513, DfCor = 513, TfCor = -257,
            Hcp = 361, Hca = 16385, Dcp = -361, Dca = 16385
        };

        Assert.Empty(limits.Violations(atTheLimit));
        Assert.Equal(12, limits.Violations(beyond).Count);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────

    private static List<SavedModelPoint> GridOfPoints(AlignmentModelCoefficients c, double siteLatitudeDeg) {
        var points = new List<SavedModelPoint>();
        var sign = siteLatitudeDeg >= 0 ? 1.0 : -1.0;
        foreach (var decDeg in new[] { -20.0, -5.0, 12.0, 28.0, 44.0, 58.0, 70.0 }) {
            foreach (var haHours in new[] { -5.0, -3.0, -1.25, 1.25, 3.0, 5.0 }) {
                var pierSide = haHours >= 0.0 ? 1 : -1;
                points.Add(FirmwarePoint(c, siteLatitudeDeg, haHours, sign * decDeg, pierSide));
            }
        }
        return points;
    }

    // A measured point as the model builder stores it: where the mount says it points, and how
    // far the sky position (which OnStepX computes with mountToObservedPlace()) is from that.
    private static SavedModelPoint FirmwarePoint(
        AlignmentModelCoefficients c, double siteLatitudeDeg, double haHours, double decDeg, int pierSide) {
        const double arcsec = Math.PI / (180.0 * 3600.0);
        var mountH = haHours * 15.0 * Math.PI / 180.0;
        var mountD = decDeg * Math.PI / 180.0;
        var (skyH, skyD) = MountToObservedPlace(c, siteLatitudeDeg, mountH, mountD, pierSide);
        return new SavedModelPoint {
            MountHAHours = haHours,
            MountDecDeg = decDeg,
            PierSide = pierSide,
            // errH = sky HA - mount HA, and the stored RA error is -errH * cos(Dec).
            PointingErrorRAArcsec = -(skyH - mountH) / arcsec * Math.Cos(mountD),
            PointingErrorDecArcsec = (skyD - mountD) / arcsec
        };
    }

    // Port of GeoAlign::mountToObservedPlace() for a GEM, OnStepX 10.28t and later.
    private static (double h, double d) MountToObservedPlace(
        AlignmentModelCoefficients c, double siteLatitudeDeg, double h, double d, int pierSide) {
        const double arcsec = Math.PI / (180.0 * 3600.0);
        const double deg = Math.PI / 180.0;
        double p = pierSide < 0 ? -1.0 : 1.0;
        double sinLat = Math.Sin(siteLatitudeDeg * deg), cosLat = Math.Cos(siteLatitudeDeg * deg);

        double ax1 = h + c.Ax1Cor * arcsec;
        double ax2 = d + c.Ax2Cor * arcsec * -p;

        double sinAx2 = Math.Sin(ax2), cosAx2 = Math.Cos(ax2);
        double sinAx1 = Math.Sin(ax1), cosAx1 = Math.Cos(ax1);

        double DOh = c.DoCor * arcsec * (1.0 / cosAx2) * p;
        double PDh = -c.PdCor * arcsec * (sinAx2 / cosAx2) * p;
        double DFd = -c.DfCor * arcsec * (cosLat * cosAx1 + sinLat * (sinAx2 / cosAx2));
        double TFh = c.TfCor * arcsec * (cosLat * sinAx1 * (1.0 / cosAx2));
        double TFd = c.TfCor * arcsec * (cosLat * cosAx1 * sinAx2 - sinLat * cosAx2);

        double COSh = Math.Cos(ax1 + c.Hcp * deg) * c.Hca * arcsec * p;
        double ia2 = ax2;
        if (p < 0.0) ia2 = sinLat >= 0.0 ? Math.PI - ax2 : -Math.PI - ax2;
        double COSd = Math.Cos(ia2 + c.Dcp * deg) * c.Dca * arcsec * p;

        double ax1c = -c.AzmCor * arcsec * cosAx1 * (sinAx2 / cosAx2) + c.AltCor * arcsec * sinAx1 * (sinAx2 / cosAx2);
        double ax2c = c.AzmCor * arcsec * sinAx1 + c.AltCor * arcsec * cosAx1;

        return (ax1 - (ax1c + PDh + DOh + TFh + COSh), ax2 - (ax2c + DFd + TFd + COSd));
    }

    private static double Rms(
        IReadOnlyCollection<SavedModelPoint> points, AlignmentModelCoefficients c,
        double siteLatitudeDeg, HarmonicTermConvention convention) {
        double sum = 0.0;
        foreach (var point in points) {
            var r = PointingModelSolver.EvaluateResidual(point, c, siteLatitudeDeg, convention);
            sum += r.ErrorRAArcsec * r.ErrorRAArcsec + r.ErrorDecArcsec * r.ErrorDecArcsec;
        }
        return Math.Sqrt(sum / points.Count);
    }

    private static void AssertNear(
        AlignmentModelCoefficients expected, AlignmentModelCoefficients actual,
        int toleranceArcsec, int tolerancePhaseDeg) {
        Assert.InRange(actual.Ax1Cor, expected.Ax1Cor - toleranceArcsec, expected.Ax1Cor + toleranceArcsec);
        Assert.InRange(actual.Ax2Cor, expected.Ax2Cor - toleranceArcsec, expected.Ax2Cor + toleranceArcsec);
        Assert.InRange(actual.AltCor, expected.AltCor - toleranceArcsec, expected.AltCor + toleranceArcsec);
        Assert.InRange(actual.AzmCor, expected.AzmCor - toleranceArcsec, expected.AzmCor + toleranceArcsec);
        Assert.InRange(actual.DoCor, expected.DoCor - toleranceArcsec, expected.DoCor + toleranceArcsec);
        Assert.InRange(actual.PdCor, expected.PdCor - toleranceArcsec, expected.PdCor + toleranceArcsec);
        Assert.InRange(actual.DfCor, expected.DfCor - toleranceArcsec, expected.DfCor + toleranceArcsec);
        Assert.InRange(actual.TfCor, expected.TfCor - toleranceArcsec, expected.TfCor + toleranceArcsec);
        Assert.InRange(actual.Hca, expected.Hca - toleranceArcsec, expected.Hca + toleranceArcsec);
        Assert.InRange(actual.Dca, expected.Dca - toleranceArcsec, expected.Dca + toleranceArcsec);
        Assert.InRange(Math.Abs(NormalizeDegrees(actual.Hcp - expected.Hcp)), 0.0, tolerancePhaseDeg);
        Assert.InRange(Math.Abs(NormalizeDegrees(actual.Dcp - expected.Dcp)), 0.0, tolerancePhaseDeg);
    }

    private static double NormalizeDegrees(double degrees) {
        while (degrees > 180.0) degrees -= 360.0;
        while (degrees <= -180.0) degrees += 360.0;
        return degrees;
    }
}
