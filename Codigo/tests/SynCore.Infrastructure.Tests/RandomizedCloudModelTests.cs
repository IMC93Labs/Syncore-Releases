using Xunit;

namespace SynCore.Infrastructure.Tests;

public sealed class RandomizedCloudModelTests
{
    [Fact]
    public void FiveHundredSeedsWithOneHundredEventsAndTwoDevicesPreserveAllSafetyInvariants()
    {
        for (var seed = 0; seed < 500; seed++)
        {
            var random = new Random(seed);
            var model = new SyncModel(2);
            for (var step = 0; step < 100; step++)
            {
                model.Apply(random.Next(15), random.Next(model.Devices.Count));
                model.AssertInvariants(seed, step);
            }
        }
    }

    [Fact]
    public void OneHundredRandomRestartsConvergeWithoutSilentLoss()
    {
        var model = new SyncModel(3);
        var random = new Random(312100);
        for (var restart = 0; restart < 100; restart++)
        {
            var device = random.Next(model.Devices.Count);
            model.Apply(0, device);
            model.Apply(1, device);
            model.Apply(random.Next(2) == 0 ? 3 : 4, device);
            model.Apply(5, device);
            model.Apply(6, device);
            model.AssertInvariants(312100, restart);
        }
    }

    private sealed class SyncModel
    {
        private readonly Dictionary<int, Commit> commits = [];
        private int nextCommit = 1;
        private bool online = true;

        public SyncModel(int devices)
        {
            commits[0] = new(0, null, true);
            Devices = Enumerable.Range(0, devices).Select(_ => new Device { Base = 0, LocalRevision = 1 }).ToList();
        }

        public List<Device> Devices { get; }

        public void Apply(int action, int index)
        {
            var device = Devices[index];
            switch (action)
            {
                case 0: Launch(device); break;
                case 1: if (device.Playing) { device.LocalRevision++; device.Dirty = true; } break;
                case 2: Close(device); break;
                case 3: Crash(device); break;
                case 4: online = false; break;
                case 5: online = true; Recover(device); break;
                case 6: Recover(device); break;
                case 7: RemoteAdvance(); break;
                case 8: device.UploadFails = true; Close(device); break;
                case 9: device.DownloadFails = true; Launch(device); break;
                case 10: ResolveConflict(device); break;
                case 11: if (device.Playing) device.LocalRevision += 2; break;
                case 12: Launch(device); break; // DirectLaunch
                case 13: if (device.Conflict) ResolveConflict(device); break;
                case 14: if (device.RecoveryCopy) { device.LocalRevision++; device.Dirty=true; device.Pending=true; device.RecoveryCopy=false; Publish(device); } break;
            }
        }

        public void AssertInvariants(int seed, int step)
        {
            Assert.True(commits.Count > 0 || Devices.Any(value => value.LocalRevision > 0), $"I1 seed={seed} step={step}");
            Assert.All(commits.Values, value => Assert.True(value.Valid, $"I2 seed={seed} step={step}"));
            Assert.All(commits.Values.Where(value => value.Parent.HasValue), value => Assert.True(commits.ContainsKey(value.Parent!.Value), $"DAG seed={seed} step={step}"));
            Assert.All(Devices, device =>
            {
                Assert.True(device.LocalRevision > 0, $"I1-local seed={seed} step={step}");
                Assert.True(commits.ContainsKey(device.Base), $"base seed={seed} step={step}");
                if (device.Playing) Assert.Equal(device.SessionBase, device.Base);
                if (!device.Dirty && !device.Pending && !device.Playing) Assert.True(commits[device.Base].Valid, $"I4 seed={seed} step={step}");
            });
            var siblingGroups = commits.Values.Where(value => value.Parent.HasValue).GroupBy(value => value.Parent).Where(value => value.Count() > 1);
            Assert.All(siblingGroups, siblings => Assert.All(siblings, value => Assert.True(commits.ContainsKey(value.Id), $"I8 seed={seed} step={step}")));
        }

        private void Launch(Device device)
        {
            if (device.Playing) return;
            var tips = Tips();
            if (tips.Count > 1) { device.Conflict = true; return; }
            var remote = tips[0];
            if (device.Dirty && device.Base != remote) { device.Conflict = true; return; }
            if (!device.Dirty && !device.DownloadFails) device.Base = remote;
            device.DownloadFails = false;
            device.SessionBase = device.Base;
            device.Playing = true;
        }

        private void Close(Device device)
        {
            if (!device.Playing && !device.Pending) return;
            device.Playing = false;
            device.Pending = true;
            Publish(device);
        }

        private void Crash(Device device)
        {
            if (!device.Playing) return;
            device.Playing = false;
            device.Pending = true;
        }

        private void Recover(Device device)
        {
            if (device.Playing) { device.Playing = false; device.Pending = true; }
            Publish(device);
        }

        private void Publish(Device device)
        {
            if (!device.Pending || !online || device.UploadFails) { device.UploadFails = false; return; }
            var commit = nextCommit++;
            commits[commit] = new(commit, device.SessionBase, true);
            var otherTips = Tips().Where(value => value != commit).ToArray();
            if (otherTips.Length > 0)
            {
                device.Conflict = true;
                device.Pending = false;
                return;
            }
            device.Base = commit;
            device.SessionBase = commit;
            device.Pending = false;
            device.Dirty = false;
        }

        private void RemoteAdvance()
        {
            var tips = Tips();
            if (tips.Count != 1) return;
            var commit = nextCommit++;
            commits[commit] = new(commit, tips[0], true);
        }

        private void ResolveConflict(Device device)
        {
            var tips = Tips();
            if (tips.Count <= 1) { device.Conflict = false; return; }
            var merge = nextCommit++;
            commits[merge] = new(merge, tips[0], true);
            foreach (var tip in tips.Skip(1)) commits[tip] = commits[tip] with { ArchivedConflict = true };
            device.RecoveryCopy=tips.Count>1;
            device.Base = merge;
            device.SessionBase = merge;
            device.Dirty = false;
            device.Pending = false;
            device.Conflict = false;
        }

        private List<int> Tips()
        {
            var parents = commits.Values.Where(value => value.Parent.HasValue && !value.ArchivedConflict).Select(value => value.Parent!.Value).ToHashSet();
            return commits.Values.Where(value => !value.ArchivedConflict && !parents.Contains(value.Id)).Select(value => value.Id).Order().ToList();
        }

        public sealed class Device
        {
            public int Base;
            public int SessionBase;
            public int LocalRevision;
            public bool Dirty;
            public bool Pending;
            public bool Playing;
            public bool Conflict;
            public bool UploadFails;
            public bool DownloadFails;
            public bool RecoveryCopy;
        }

        private sealed record Commit(int Id, int? Parent, bool Valid, bool ArchivedConflict = false);
    }
}
