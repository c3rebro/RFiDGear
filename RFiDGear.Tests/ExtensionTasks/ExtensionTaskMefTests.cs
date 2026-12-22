#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.ComponentModel.Composition.Hosting;
using System.ComponentModel.Composition.Primitives;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

using RFiDGear.Contracts;
using RFiDGear.ExtensionSdk;
using RFiDGear.Infrastructure;
using RFiDGear.Services.ExtensionTasks;

using Serilog.Events;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// A task of an extension reaches the host through MEF, from an extensions folder that may contain anything. These tests compose
    /// a <see cref="MefHelper"/> through its test seam (as the tests of the secure key providers do) and check that tasks are found,
    /// that two extensions cannot fight over an id, and that a broken task export costs the host nothing.
    /// </summary>
    public class ExtensionTaskMefTests
    {
        private const string GoodFile = "RFiDGear.Extensions.A.Good.dll";
        private const string OtherFile = "RFiDGear.Extensions.B.Other.dll";
        private const string Secret = "secret-0123456789ABCDEF";

        [Fact]
        public void TheAttribute_ExportsTheTaskContract_AndCarriesItsIdAndName()
        {
            var attribute = typeof(ReadTask).GetCustomAttribute<ExtensionTaskAttribute>()!;

            Assert.Equal("acme.read", attribute.Id);
            Assert.Equal("Read the tag", attribute.DisplayName);
            Assert.Equal(typeof(IExtensionTask), attribute.ContractType);
            Assert.NotNull(typeof(ExtensionTaskAttribute).GetCustomAttribute<MetadataAttributeAttribute>());
        }

        [Fact]
        public async Task ATaskWithTheAttribute_IsFoundThroughMef_AndRuns()
        {
            using var folder = new TempFolder();
            folder.Touch(GoodFile);
            using var composed = new Composed(folder.FullPath, Catalogs((GoodFile, () => new TypeCatalog(typeof(ReadTask)))));

            var registry = ExtensionTaskRegistry.FromContainer(composed.Helper.Container);
            var result = await registry.ExecuteAsync("acme.read", new ExtensionTaskRegistryTests.FakeContext(), CancellationToken.None);

            Assert.Equal(new[] { new ExtensionTaskKindInfo("acme.read", "Read the tag") }, registry.Kinds);
            Assert.Equal(ExtensionTaskStatus.NoError, result.Status);
            Assert.Equal("Read", result.Detail);
        }

        [Fact]
        public void TwoExtensionFilesThatUseOneId_GiveNeitherTask()
        {
            using var folder = new TempFolder();
            folder.Touch(GoodFile);
            folder.Touch(OtherFile);
            using var composed = new Composed(
                folder.FullPath,
                Catalogs(
                    (GoodFile, () => new TypeCatalog(typeof(ReadTask), typeof(WriteTask))),
                    (OtherFile, () => new TypeCatalog(typeof(SecondReadTask)))));

            var registry = ExtensionTaskRegistry.FromContainer(composed.Helper.Container);

            Assert.Equal(new[] { "acme.write" }, registry.Kinds.Select(kind => kind.Id));
        }

        [Fact]
        public void AnExtensionWhoseTaskMetadataCannotBeRead_IsSkipped_AndTheOtherStays()
        {
            using var logs = CapturedLogs.Install();
            using var folder = new TempFolder();
            folder.Touch(GoodFile);
            var broken = folder.Touch(OtherFile);
            using var composed = new Composed(
                folder.FullPath,
                Catalogs(
                    (GoodFile, () => new TypeCatalog(typeof(ReadTask))),
                    (OtherFile, () => new TypeCatalog(typeof(UnreadableMetadataTask)))));

            var registry = ExtensionTaskRegistry.FromContainer(composed.Helper.Container);

            Assert.Equal(new[] { "acme.read" }, registry.Kinds.Select(kind => kind.Id));
            var skipped = Assert.Single(composed.Helper.LastLoadResults, result => !result.Loaded);
            Assert.Equal(broken, skipped.AssemblyPath);
            Assert.Contains(logs.From(nameof(MefHelper)), e => e.Level == LogEventLevel.Error && e.RenderMessage().Contains("skipped", StringComparison.Ordinal));
        }

        [Fact]
        public void ATaskExportThatBreaksAfterTheProbe_CostsTheHostNothing_AndNothingOfItIsKept()
        {
            using var logs = CapturedLogs.Install();
            using var folder = new TempFolder();
            var fragile = folder.Touch(GoodFile);

            // Passes its probe (the first read of the metadata), then fails like an export that changes under the host. It exports only
            // the task contract, so only the query that the host makes for tasks can notice.
            using var composed = new Composed(folder.FullPath, Catalogs((GoodFile, () => new LateBreakingTaskCatalog())));

            var registry = ExtensionTaskRegistry.FromContainer(composed.Helper.Container);

            Assert.Empty(registry.Kinds);
            var result = Assert.Single(composed.Helper.LastLoadResults);
            Assert.False(result.Loaded);
            Assert.Equal(fragile, result.AssemblyPath);
            Assert.IsType<InvalidOperationException>(result.Error);

            // Only the type of the original survives: not its message, and not the original as an inner exception.
            Assert.DoesNotContain(Secret, result.Error!.ToString(), StringComparison.Ordinal);
            Assert.Null(result.Error.InnerException);
            Assert.Contains(nameof(InvalidOperationException), result.Error.Message, StringComparison.Ordinal);
            Assert.All(logs.All().Select(CapturedLogs.EverythingWrittenFor), text => Assert.DoesNotContain(Secret, text, StringComparison.Ordinal));
        }

        private static Func<string, ComposablePartCatalog> Catalogs(params (string File, Func<ComposablePartCatalog> Create)[] byFile) =>
            path => byFile.FirstOrDefault(entry => entry.File == Path.GetFileName(path)).Create?.Invoke() ?? new AssemblyCatalog(path);

        [ExtensionTask("acme.read", "Read the tag")]
        public sealed class ReadTask : IExtensionTask
        {
            public string CreateDefaultPayload() => "<read/>";

            public string? Validate(string payload) => null;

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken) =>
                Task.FromResult(new ExtensionTaskResult(ExtensionTaskStatus.NoError, "Read"));
        }

        [ExtensionTask("acme.read", "Second read")]
        public sealed class SecondReadTask : IExtensionTask
        {
            public string CreateDefaultPayload() => string.Empty;

            public string? Validate(string payload) => null;

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken) =>
                Task.FromResult(ExtensionTaskResult.Success);
        }

        [ExtensionTask("acme.write", "Write the tag")]
        public sealed class WriteTask : IExtensionTask
        {
            public string CreateDefaultPayload() => "<write/>";

            public string? Validate(string payload) => null;

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken) =>
                Task.FromResult(ExtensionTaskResult.Success);
        }

        [Export(typeof(IExtensionTask))]
        [UnreadableTaskMetadata]
        public sealed class UnreadableMetadataTask : IExtensionTask
        {
            public string CreateDefaultPayload() => string.Empty;

            public string? Validate(string payload) => null;

            public Task<ExtensionTaskResult> ExecuteAsync(IExtensionTaskContext context, CancellationToken cancellationToken) =>
                Task.FromResult(ExtensionTaskResult.Success);
        }

        [MetadataAttribute]
        [AttributeUsage(AttributeTargets.Class)]
        public sealed class UnreadableTaskMetadataAttribute : Attribute
        {
            public string Id => throw new InvalidOperationException("The metadata cannot be read.");

            public string DisplayName => "Unreadable";
        }

        /// <summary>A catalog with one task export whose metadata can be read once and then throws.</summary>
        private sealed class LateBreakingTaskCatalog : ComposablePartCatalog
        {
            private readonly IQueryable<ComposablePartDefinition> _parts =
                new ComposablePartDefinition[] { new LateBreakingTaskPart() }.AsQueryable();

            public override IQueryable<ComposablePartDefinition> Parts => _parts;
        }

        private sealed class LateBreakingTaskPart : ComposablePartDefinition
        {
            public override IEnumerable<ExportDefinition> ExportDefinitions { get; } = new ExportDefinition[] { new FlakyTaskExport() };

            public override IEnumerable<ImportDefinition> ImportDefinitions => Array.Empty<ImportDefinition>();

            public override ComposablePart CreatePart() => throw new NotSupportedException();
        }

        private sealed class FlakyTaskExport : ExportDefinition
        {
            private readonly Dictionary<string, object?> _metadata = new Dictionary<string, object?>
            {
                ["ExportTypeIdentity"] = AttributedModelServices.GetTypeIdentity(typeof(IExtensionTask)),
                ["Id"] = "flaky.task",
                ["DisplayName"] = "Flaky",
            };

            private int _reads;

            public override string ContractName => AttributedModelServices.GetContractName(typeof(IExtensionTask));

            public override IDictionary<string, object?> Metadata =>
                Interlocked.Increment(ref _reads) == 1
                    ? _metadata
                    : throw new InvalidOperationException($"The metadata changed after it was probed ({Secret}).");
        }

        private sealed class Composed : IDisposable
        {
            public Composed(string extensionsPath, Func<string, ComposablePartCatalog> catalogFactory)
            {
                Helper = new MefHelper(extensionsPath, typeof(IRFiDGearExtensionHost).Assembly, catalogFactory);
                Helper.Compose();
            }

            public MefHelper Helper { get; }

            public void Dispose()
            {
                // MefHelper implements IDisposable explicitly, so it is only reachable through the interface.
                IDisposable helper = Helper;
                helper.Dispose();
            }
        }

        private sealed class TempFolder : IDisposable
        {
            public TempFolder()
            {
                FullPath = Directory.CreateTempSubdirectory("RFiDGearExtensionTasks").FullName;
            }

            public string FullPath { get; }

            public string Touch(string fileName)
            {
                var path = Path.Combine(FullPath, fileName);
                File.WriteAllBytes(path, Array.Empty<byte>());
                return path;
            }

            public void Dispose()
            {
                try
                {
                    Directory.Delete(FullPath, true);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // A loaded assembly keeps its file mapped; the OS temp cleanup removes the folder later.
                }
            }
        }
    }
}
