using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using NINA.Plugin.OnStepXTools.Equipment;
using NINA.Plugin.OnStepXTools.Model;
using NINA.Plugin.OnStepXTools.ModelManagement;
using Xunit;

namespace NINA.Plugin.OnStepXTools.Tests {

    public sealed class OnStepXMountProtocolTests {
        [Fact]
        public async Task CoefficientWrite_Gem_UsesIntegerMap_ActivatesAndVerifies() {
            var simulator = new OnStepXSimulator { MountType = MountType.GEM };
            var mount = new OnStepXMount(simulator);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients {
                Ax1Cor = 1,
                Ax2Cor = -3,
                AltCor = 30,
                AzmCor = -41,
                DoCor = 5,
                PdCor = 6,
                DfCor = 78,
                TfCor = -8,
                Hcp = 12,
                Hca = 12,
                Dcp = -14,
                Dca = 14
            });

            Assert.Contains(":SX07,78#", simulator.Commands);
            Assert.DoesNotContain(simulator.Commands, c => c.StartsWith(":SX09,", StringComparison.Ordinal) && c != ":SX09,2#");
            Assert.Contains(":SX09,2#", simulator.Commands);
            Assert.True(simulator.ModelIsReady);
            Assert.Empty(simulator.Faults);

            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(78, readback!.DfCor);
            Assert.Equal(-8, readback.TfCor);
            Assert.Equal(12, readback.Hcp);
            Assert.Equal(12, readback.Hca);
            Assert.Equal(-14, readback.Dcp);
            Assert.Equal(14, readback.Dca);
        }

        [Fact]
        public async Task CoefficientWrite_ActivatesOnlyAfterTheReadBack() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 10, DoCor = 20, Dca = 5 });

            Assert.Equal(":SX09,2#", simulator.Commands[^1]);
            var lastRead = simulator.Commands.FindLastIndex(c => c.StartsWith(":GX0", StringComparison.Ordinal));
            var lastWrite = simulator.Commands.FindLastIndex(c => c.StartsWith(":SX0", StringComparison.Ordinal) && c != ":SX09,2#");
            Assert.True(lastWrite < lastRead);
            Assert.True(simulator.ModelIsReady);
        }

        [Fact]
        public async Task CoefficientWrite_BeyondTheOnStepXLimits_SendsNothing() {
            var simulator = new OnStepXSimulator { FirmwareVersion = "10.31b" };
            var mount = new OnStepXMount(simulator);
            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 111, DoCor = 222 });
            simulator.Commands.Clear();

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients {
                    Ax1Cor = 5, DoCor = 6, PdCor = -586, TfCor = -463
                }));

            Assert.Contains("pdCor -586 (limit 512)", ex.Message);
            Assert.Contains("tfCor -463 (limit 256)", ex.Message);
            Assert.DoesNotContain(simulator.Commands, c => c.StartsWith(":SX0", StringComparison.Ordinal));
            // The model that was in the mount is still there, and still active.
            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(111, readback!.Ax1Cor);
            Assert.Equal(222, readback.DoCor);
            Assert.True(simulator.ModelIsReady);
        }

        [Fact]
        public async Task CoefficientWrite_FirmwareWithoutLimits_AcceptsLargeValues() {
            var simulator = new OnStepXSimulator { FirmwareVersion = "10.28s", EnforceCoefficientLimits = false };
            var mount = new OnStepXMount(simulator);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { PdCor = -586, TfCor = -463 });

            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(-586, readback!.PdCor);
            Assert.Equal(-463, readback.TfCor);
            Assert.True(simulator.ModelIsReady);
        }

        // A mount that already holds an active model (ax1Cor 111, doCor 222), with its command log emptied.
        private static async Task<(OnStepXSimulator simulator, OnStepXMount mount)> MountWithModelAsync(string firmware = "10.31b") {
            var simulator = new OnStepXSimulator { FirmwareVersion = firmware };
            var mount = new OnStepXMount(simulator);
            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 111, DoCor = 222 });
            simulator.Commands.Clear();
            return (simulator, mount);
        }

        [Fact]
        public async Task CoefficientWrite_RefusedByTheMount_PutsThePreviousModelBack() {
            // The version is not known to have limits, but the mount refuses the value anyway.
            var (simulator, mount) = await MountWithModelAsync("10.28x");

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients {
                    Ax1Cor = 5, DoCor = 6, PdCor = -586, TfCor = -463
                }));

            Assert.Contains("pdCor -586: refused", ex.Message);
            Assert.Contains("has been put back", ex.Message);
            Assert.DoesNotContain(":SX09,2#", simulator.Commands);
            Assert.DoesNotContain(":SX09,0#", simulator.Commands);
            // Nothing after the refused term was sent.
            Assert.DoesNotContain(":SX08,-463#", simulator.Commands);
            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(111, readback!.Ax1Cor);
            Assert.Equal(222, readback.DoCor);
            Assert.Equal(0, readback.PdCor);
            Assert.True(simulator.ModelIsReady);
        }

        [Fact]
        public async Task CoefficientWrite_ValueNotStored_PutsThePreviousModelBackAndDoesNotActivate() {
            // The mount answers 1 but the read-back differs: the read-back decides.
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);
            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 111 });
            simulator.Commands.Clear();
            simulator.SilentlyDroppedRegister = '4';

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 6 }));

            Assert.Contains("doCor: sent 6, read 0", ex.Message);
            Assert.DoesNotContain("refused", ex.Message);
            Assert.Contains("has been put back", ex.Message);
            Assert.DoesNotContain(":SX09,2#", simulator.Commands);
            // It was sent once more before giving up.
            Assert.Equal(2, simulator.Commands.Count(c => c == ":SX04,6#"));
            Assert.Equal(111, (await mount.GetCoefficientsAsync())!.Ax1Cor);
        }

        [Fact]
        public async Task CoefficientWrite_MountBusy_LeavesTheModelUnchanged() {
            // While OnStepX slews it refuses every :SX0n command.
            var (simulator, mount) = await MountWithModelAsync();
            simulator.Refuse = c => c.StartsWith(":SX0", StringComparison.Ordinal);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 6 }));

            Assert.Contains("ax1Cor 5: refused", ex.Message);
            Assert.Contains("is unchanged", ex.Message);
            // The first write was tried twice; nothing else, so no clear and no activation.
            Assert.Equal(new[] { ":SX00,5#", ":SX00,5#" },
                simulator.Commands.Where(c => c.StartsWith(":SX0", StringComparison.Ordinal)));
            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(111, readback!.Ax1Cor);
            Assert.Equal(222, readback.DoCor);
            Assert.True(simulator.ModelIsReady);
        }

        [Fact]
        public async Task CoefficientWrite_SlewStartsHalfway_SaysThatTheModelMayBeIncomplete() {
            var (simulator, mount) = await MountWithModelAsync();
            var busy = false;
            simulator.Refuse = c => {
                if (c.StartsWith(":SX04,", StringComparison.Ordinal)) busy = true;
                return busy && c.StartsWith(":SX0", StringComparison.Ordinal);
            };

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, Ax2Cor = 6, DoCor = 7 }));

            Assert.Contains("doCor 7: refused", ex.Message);
            Assert.Contains("may now be incomplete", ex.Message);
            Assert.DoesNotContain("put back.", ex.Message);
            Assert.DoesNotContain("was cleared", ex.Message);
            Assert.Equal(5, (await mount.GetCoefficientsAsync())!.Ax1Cor);
        }

        [Fact]
        public async Task CoefficientWrite_ConnectionLostHalfway_DoesNotSayRefused() {
            var (simulator, mount) = await MountWithModelAsync();
            // From the fifth coefficient on nothing reaches the mount and nothing comes back.
            var gone = false;
            simulator.Refuse = c => { if (c.StartsWith(":SX04,", StringComparison.Ordinal)) gone = true; return gone; };
            simulator.LoseReply = c => gone;

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, Ax2Cor = 6, DoCor = 7 }));

            Assert.Contains("doCor: no reply", ex.Message);
            Assert.DoesNotContain("refused)", ex.Message);
            Assert.Contains("may now be incomplete", ex.Message);
        }

        [Fact]
        public async Task CoefficientWrite_OneCommandLost_IsSentAgain() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);
            // The first write of doCor never reaches the mount.
            var lost = false;
            simulator.Refuse = c => c == ":SX04,7#" && !lost && (lost = true);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 7 });

            Assert.Equal(7, (await mount.GetCoefficientsAsync())!.DoCor);
            Assert.True(simulator.ModelIsReady);
        }

        [Fact]
        public async Task CoefficientWrite_PreviousModelCannotBePutBack_ClearsTheModel() {
            var (simulator, mount) = await MountWithModelAsync();
            simulator.SilentlyDroppedRegister = '5';
            // The new ax1Cor is accepted, writing the old one back is not.
            var ax1Writes = 0;
            simulator.Refuse = c => c.StartsWith(":SX00,", StringComparison.Ordinal) && ++ax1Writes > 1;

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, PdCor = 6 }));

            Assert.Contains("pdCor: sent 6, read 0", ex.Message);
            Assert.Contains("was cleared", ex.Message);
            Assert.Contains(":SX09,0#", simulator.Commands);
            Assert.DoesNotContain(":SX09,2#", simulator.Commands);
            Assert.False(simulator.ModelIsReady);
            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(0, readback!.Ax1Cor);
            Assert.Equal(0, readback.DoCor);
        }

        [Fact]
        public async Task CoefficientWrite_LostReplies_DoNotCostTheModel() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);
            // The first reply to each of these gets lost: a read before the write, a write, a read
            // during the read-back, and the activation.
            var lost = new HashSet<string>();
            var doReads = 0;
            simulator.LoseReply = c =>
                (c is ":GX02#" or ":SX05,6#" or ":SX09,2#" && lost.Add(c)) ||
                (c == ":GX04#" && ++doReads == 2);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 7, PdCor = 6 });

            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(5, readback!.Ax1Cor);
            Assert.Equal(7, readback.DoCor);
            Assert.Equal(6, readback.PdCor);
            Assert.True(simulator.ModelIsReady);
            Assert.DoesNotContain(":SX09,0#", simulator.Commands);
        }

        [Fact]
        public async Task CoefficientWrite_ActivationRefused_IsReported() {
            var simulator = new OnStepXSimulator { Refuse = c => c == ":SX09,2#" };
            var mount = new OnStepXMount(simulator);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 6 }));

            Assert.Contains("did not confirm the activation", ex.Message);
            Assert.Equal(2, simulator.Commands.Count(c => c == ":SX09,2#"));
            Assert.False(simulator.ModelIsReady);
            Assert.DoesNotContain(":SX09,0#", simulator.Commands);
        }

        [Fact]
        public async Task CoefficientWrite_MountTypeNotReported_SendsNothing() {
            // Without the mount type the register of dfCor is not known.
            var simulator = new OnStepXSimulator { MountType = MountType.Fork, LoseReply = c => c == ":GXEM#" };
            var mount = new OnStepXMount(simulator);

            var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { DfCor = 42 }));

            Assert.Contains("mount type", ex.Message);
            Assert.DoesNotContain(simulator.Commands, c => c.StartsWith(":SX0", StringComparison.Ordinal));
        }

        [Fact]
        public async Task CoefficientWrite_CancelledBeforeTheFirstWrite_SendsNothing() {
            using var cts = new CancellationTokenSource();
            var simulator = new OnStepXSimulator();
            // Cancel during the last read before the writes would start.
            simulator.Refuse = c => { if (c == ":GX0d#") cts.Cancel(); return false; };
            var mount = new OnStepXMount(simulator);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5 }, cts.Token));

            Assert.Contains(":GX0d#", simulator.Commands);
            Assert.DoesNotContain(simulator.Commands, c => c.StartsWith(":SX0", StringComparison.Ordinal));
        }

        [Fact]
        public async Task CoefficientWrite_CancelledHalfway_StillWritesTheWholeModel() {
            using var cts = new CancellationTokenSource();
            var simulator = new OnStepXSimulator();
            // Cancel as soon as the first coefficient arrives; nothing is refused.
            simulator.Refuse = c => { if (c.StartsWith(":SX00,", StringComparison.Ordinal)) cts.Cancel(); return false; };
            var mount = new OnStepXMount(simulator);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { Ax1Cor = 5, DoCor = 6, Dca = 7 }, cts.Token);

            var readback = await mount.GetCoefficientsAsync();
            Assert.Equal(5, readback!.Ax1Cor);
            Assert.Equal(6, readback.DoCor);
            Assert.Equal(7, readback.Dca);
            Assert.True(simulator.ModelIsReady);
        }

        [Theory]
        [InlineData(MountType.Fork)]
        [InlineData(MountType.AltAz)]
        [InlineData(MountType.Fork_TA)]
        [InlineData(MountType.AltAz_Unlimited)]
        public async Task CoefficientWrite_ForkAndAltAzFamilies_UseRegisterSixForDfCor(MountType mountType) {
            var simulator = new OnStepXSimulator { MountType = mountType };
            var mount = new OnStepXMount(simulator);

            await mount.WriteCoefficientsAsync(new AlignmentModelCoefficients { DfCor = 42 });

            Assert.Contains(":SX06,42#", simulator.Commands);
            Assert.DoesNotContain(":SX07,42#", simulator.Commands);
            Assert.Empty(simulator.Faults);
        }

        [Fact]
        public async Task DangerousSettingsCommandsUseVerifiedFirmwareSpelling() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);

            await mount.SetHomePositionAsync();
            await mount.SetPauseAtHomeAsync(true);
            await mount.SetGotoBuzzerAsync(true);
            await mount.SetAutoMeridianFlipAsync(true);
            await mount.SetPreferredPierSideAsync(PreferredPierSide.Best);
            await mount.TriggerMeridianFlipAsync();
            await mount.SetLocationAsync(longitudeDeg: -122.25, latitudeDeg: 37.5, elevationM: 15.2);
            await mount.SetGuideRateAsync(3);
            await mount.SetSlewSpeedAsync(SlewSpeed.Fast);
            await mount.SetBacklashAsync(12, 13);
            await mount.SetLimitsAsync(-5, 80, 7.5, -2.5);

            Assert.Contains(":hF#", simulator.Commands);
            Assert.Contains(":SX98,1#", simulator.Commands);
            Assert.Contains(":SX97,1#", simulator.Commands);
            Assert.Contains(":SX95,1#", simulator.Commands);
            Assert.Contains(":SX96,B#", simulator.Commands);
            Assert.Contains(":MN#", simulator.Commands);
            Assert.Contains(":Sv15.2#", simulator.Commands);
            Assert.Contains(":R3#", simulator.Commands);
            Assert.Contains(":SX93,2#", simulator.Commands);
            Assert.Contains(":$BR12#", simulator.Commands);
            Assert.Contains(":$BD13#", simulator.Commands);
            Assert.Contains(":SXE9,30#", simulator.Commands);
            Assert.Contains(":SXEA,-10#", simulator.Commands);

            Assert.DoesNotContain(":FH#", simulator.Commands);
            Assert.DoesNotContain(simulator.Commands, c => c.StartsWith(":SXE7", StringComparison.Ordinal));
            Assert.DoesNotContain(":Mf#", simulator.Commands);
            Assert.False(simulator.FocuserHomed);
            Assert.Equal(25600, simulator.PecWormSteps);
            Assert.Empty(simulator.Faults);
        }

        [Fact]
        public async Task NewSettingsCommands_SendExpectedProtocolStrings() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);

            await mount.RevertAxisAsync(1);
            await mount.ClearEepromAsync();
            await mount.ContinueGotoAfterPauseAsync();
            await mount.SetEncoderOriginAsync();
            await mount.SetCompensatedTrackingAxisAsync(CompensatedTrackingAxis.Dual);
            await mount.SetRuntimeAxisConfigAsync(true);

            Assert.Contains(":SXA1,R#", simulator.Commands);
            Assert.Contains(":ENVRESET#", simulator.Commands);
            Assert.Contains(":SX99,1#", simulator.Commands);
            Assert.Contains(":SEO#", simulator.Commands);
            Assert.Contains(":T2#", simulator.Commands);
            Assert.Contains(":SXAC,0#", simulator.Commands);
            Assert.Empty(simulator.Faults);
        }

        [Fact]
        public async Task ReloadSettingsAsync_PopulatesStateFromMount() {
            var simulator = new OnStepXSimulator { MountType = MountType.GEM };
            var mount = new OnStepXMount(simulator);

            await mount.ReloadSettingsAsync();

            Assert.True(mount.State.TrackingEnabled);
            Assert.Equal(5, mount.State.GuideRateIndex);
            Assert.Equal("X", mount.State.LastError);
            Assert.Equal(MountType.GEM, mount.State.MountType);
            Assert.Equal(PreferredPierSide.Best, mount.State.PreferredPierSide);
            Assert.Equal(12, mount.State.BacklashAxis1Arcsec);
            Assert.Equal(13, mount.State.BacklashAxis2Arcsec);
            Assert.Equal(-5, mount.State.LimitMinAltDeg);
            Assert.Equal(85, mount.State.LimitMaxAltDeg);
            Assert.Equal(7.5, mount.State.LimitEastPastMeridian);
            Assert.Equal(-2.5, mount.State.LimitWestPastMeridian);
            Assert.Equal("+37*30:00", mount.State.LatitudeDMS);
            Assert.Equal("-122*15:00", mount.State.LongitudeDMS);
            Assert.Equal("15.2", mount.State.Elevation);
            Assert.Empty(mount.State.Axis1Params);
            Assert.Empty(mount.State.Axis2Params);
            Assert.Empty(simulator.Faults);
        }

        [Fact]
        public async Task SaveAxisAsync_PushesEditedParamsThenReloadsThatAxis() {
            var simulator = new OnStepXSimulator();
            simulator.AxisParams[1] = new Dictionary<int, string> {
                [1] = "5,0,10,4,$1"
            };
            var mount = new OnStepXMount(simulator);

            await mount.ReloadSettingsAsync();
            Assert.Single(mount.State.Axis1Params);
            Assert.Equal("Steps/degree", mount.State.Axis1Params[0].Name);
            Assert.Equal("5", mount.State.Axis1Params[0].CurrentValue);

            mount.State.Axis1Params[0].EditValue = "7";
            await mount.SaveAxisAsync(1);

            Assert.Contains(":SXA1,1,7#", simulator.Commands);
            Assert.Empty(simulator.Faults);
        }

        [Theory]
        [InlineData(ServoCalibrationCommand.TrackNormally,     ":SX4E,T#")]
        [InlineData(ServoCalibrationCommand.TrackFixedRate,    ":SX4E,F#")]
        [InlineData(ServoCalibrationCommand.RecordCalibration, ":SX4E,R#")]
        [InlineData(ServoCalibrationCommand.StopRecording,     ":SX4E,W#")]
        [InlineData(ServoCalibrationCommand.ClearBuffer,       ":SX4E,!#")]
        [InlineData(ServoCalibrationCommand.LoadCalibration,   ":SX4E,L#")]
        [InlineData(ServoCalibrationCommand.SaveCalibration,   ":SX4E,S#")]
        [InlineData(ServoCalibrationCommand.LoadBackup,        ":SX4E,V#")]
        [InlineData(ServoCalibrationCommand.SaveBackup,        ":SX4E,B#")]
        [InlineData(ServoCalibrationCommand.HighPassFilter,    ":SX4E,H#")]
        [InlineData(ServoCalibrationCommand.LowPassFilter,     ":SX4E,A#")]
        public async Task ServoCalibrationAsync_SendsExpectedCommand(ServoCalibrationCommand cmd, string expectedCommand) {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);

            await mount.ServoCalibrationAsync(cmd);

            Assert.Contains(expectedCommand, simulator.Commands);
            Assert.Empty(simulator.Faults);
        }

        [Fact]
        public async Task StarUploadOrchestrator_ResetsUploadsComputesOnceAndSavesAfterVerify() {
            var simulator = new OnStepXSimulator();
            var mount = new OnStepXMount(simulator);
            var points = new[] {
                Point(0, 1),
                Point(1, -1),
                Point(2, 1)
            };

            var coefficients = await AlignmentUploadOrchestrator.UploadAndComputeAsync(
                mount,
                points,
                saveToEeprom: true,
                delayAsync: (_, _) => Task.CompletedTask,
                CancellationToken.None);

            Assert.NotNull(coefficients);
            Assert.Equal(1, simulator.Commands.Count(c => c == ":SX09,0#"));
            Assert.Equal(1, simulator.Commands.Count(c => c == ":SX09,1#"));
            Assert.True(simulator.Commands.IndexOf(":SX09,0#") < simulator.Commands.IndexOf(":SX0A,01:00:00#"));
            var computeIndex = simulator.Commands.IndexOf(":SX09,1#");
            Assert.True(computeIndex > simulator.Commands.LastIndexOf(":SX0E,1#"));
            Assert.DoesNotContain(
                simulator.Commands.Skip(computeIndex + 1),
                c => c.StartsWith(":SX0", StringComparison.Ordinal) &&
                     c.Length > 4 &&
                     (c[4] is 'A' or 'B' or 'C' or 'D' or 'E'));
            Assert.True(simulator.Commands.IndexOf(":AW#") > simulator.Commands.IndexOf(":SX09,1#"));
            Assert.Equal(1, simulator.AwCount);
            Assert.Empty(simulator.Faults);
        }

        private static AlignmentPoint Point(int index, int pierSide) => new() {
            Index = index,
            ActualHAHours = index + 1,
            ActualDecDeg = 20 + index,
            MountHAHours = index + 1.1,
            MountDecDeg = 20.5 + index,
            PierSide = pierSide,
            State = AlignmentPointState.Added
        };
    }
}
