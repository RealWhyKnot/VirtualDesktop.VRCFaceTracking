using System;
using System.IO;
using System.IO.MemoryMappedFiles;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Extensions.Logging.Abstractions;
using VRCFaceTracking;
using Xunit;

namespace VirtualDesktop.FaceTracking.Tests
{
    public class TrackingModuleTests
    {
        private sealed class TestTrackingModule : TrackingModule
        {
            public TestTrackingModule(string mapName, string eventName)
                : base(mapName, eventName)
            {
                Logger = NullLogger.Instance;
                ModuleInformation = new ModuleMetadata();
            }
        }

        [Fact]
        public void Initialize_ReturnsFalse_AndTeardownIsSafe_WhenMapIsMissing()
        {
            string suffix = Guid.NewGuid().ToString("N");
            var module = new TestTrackingModule(
                $"VirtualDesktop.BodyState.Test.{suffix}",
                $"VirtualDesktop.BodyStateEvent.Test.{suffix}");

            Assert.Equal((false, false), module.Initialize(true, true));
            module.Teardown();
        }

        [Fact]
        public void Initialize_CleansUpMappedFileAndView_WhenEventIsMissing()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mapName = $"VirtualDesktop.BodyState.Test.{suffix}";
            string eventName = $"VirtualDesktop.BodyStateEvent.Test.{suffix}";

            var mmf = MemoryMappedFile.CreateNew(mapName, Marshal.SizeOf<FaceState>());
            var module = new TestTrackingModule(mapName, eventName);

            try
            {
                Assert.Equal((false, false), module.Initialize(true, true));
            }
            finally
            {
                mmf.Dispose();
            }

            Assert.Throws<FileNotFoundException>(() => MemoryMappedFile.OpenExisting(mapName));
            module.Teardown();
        }

        [Fact]
        public void Initialize_CleansUpMappedFile_WhenViewCreationFails()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mapName = $"VirtualDesktop.BodyState.Test.{suffix}";
            string eventName = $"VirtualDesktop.BodyStateEvent.Test.{suffix}";

            var mmf = MemoryMappedFile.CreateNew(mapName, 4);
            var module = new TestTrackingModule(mapName, eventName);

            try
            {
                Assert.Equal((false, false), module.Initialize(true, true));
            }
            finally
            {
                mmf.Dispose();
            }

            Assert.Throws<FileNotFoundException>(() => MemoryMappedFile.OpenExisting(mapName));
            module.Teardown();
        }

        [Fact]
        public void Teardown_ReleasesPointerAndHandles_AndIsIdempotent()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mapName = $"VirtualDesktop.BodyState.Test.{suffix}";
            string eventName = $"VirtualDesktop.BodyStateEvent.Test.{suffix}";

            var mmf = MemoryMappedFile.CreateNew(mapName, Marshal.SizeOf<FaceState>());
            var ev = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
            var module = new TestTrackingModule(mapName, eventName);

            try
            {
                Assert.Equal((true, true), module.Initialize(true, true));
                module.Teardown();
                module.Teardown();
            }
            finally
            {
                ev.Dispose();
                mmf.Dispose();
            }

            Assert.Throws<FileNotFoundException>(() => MemoryMappedFile.OpenExisting(mapName));
            Assert.Throws<WaitHandleCannotBeOpenedException>(() => EventWaitHandle.OpenExisting(eventName));
        }

        [Fact]
        public void Initialize_SucceedsOnRetryAfterMissingEventFailure()
        {
            string suffix = Guid.NewGuid().ToString("N");
            string mapName = $"VirtualDesktop.BodyState.Test.{suffix}";
            string eventName = $"VirtualDesktop.BodyStateEvent.Test.{suffix}";

            var mmf = MemoryMappedFile.CreateNew(mapName, Marshal.SizeOf<FaceState>());
            var module = new TestTrackingModule(mapName, eventName);
            EventWaitHandle ev = null;

            try
            {
                Assert.Equal((false, false), module.Initialize(true, true));

                ev = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
                Assert.Equal((true, true), module.Initialize(true, true));
                module.Teardown();
            }
            finally
            {
                ev?.Dispose();
                mmf.Dispose();
            }

            Assert.Throws<FileNotFoundException>(() => MemoryMappedFile.OpenExisting(mapName));
            Assert.Throws<WaitHandleCannotBeOpenedException>(() => EventWaitHandle.OpenExisting(eventName));
        }
    }
}
