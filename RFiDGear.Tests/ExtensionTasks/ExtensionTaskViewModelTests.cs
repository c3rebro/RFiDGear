#nullable enable
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Xml.Linq;
using System.Xml.Serialization;

using RFiDGear.Contracts;
using RFiDGear.Infrastructure;
using RFiDGear.Infrastructure.ExtensionHost;
using RFiDGear.Infrastructure.FileAccess;
using RFiDGear.Infrastructure.Tasks;
using RFiDGear.Models;
using RFiDGear.Services.ExtensionTasks;
using RFiDGear.ViewModel.TaskSetupViewModels;

using Xunit;

namespace RFiDGear.Tests.ExtensionTasks
{
    /// <summary>
    /// The one task of the project that stands for every kind of task of an extension (<see cref="ExtensionTaskViewModel"/>): what the
    /// project file holds for it is a promise (the id of the kind and the payload as the extension wrote it), it loads and is written
    /// back unchanged whether the extension is installed or not, and it does not change the revision of a project that never had one.
    /// </summary>
    public class ExtensionTaskViewModelTests : IsolatedProjectTestBase
    {
        private static Task OnSta(Action action) => StaTestRunner.RunOnStaThreadAsync(() =>
        {
            action();

            return Task.CompletedTask;
        });

        private static ExtensionTaskViewModel Task1(string kind = "default.kind", string payload = "<settings/>", string index = "9") => new ExtensionTaskViewModel
        {
            KindId = kind,
            Payload = payload,
            CurrentTaskIndex = index,
            SelectedTaskDescription = "reads the tag"
        };

        private static string Serialize(ChipTaskHandlerModel model)
        {
            using var stream = new MemoryStream();
            new XmlSerializer(typeof(ChipTaskHandlerModel)).Serialize(stream, model);

            return System.Text.Encoding.UTF8.GetString(stream.ToArray());
        }

        private static ChipTaskHandlerModel Deserialize(string xml)
        {
            using var reader = new StringReader(xml);

            return (ChipTaskHandlerModel)new XmlSerializer(typeof(ChipTaskHandlerModel)).Deserialize(reader)!;
        }

        private static ExtensionTaskViewModel RoundTrip(ExtensionTaskViewModel task)
        {
            var model = new ChipTaskHandlerModel();
            model.TaskCollection.Add(task);

            return (ExtensionTaskViewModel)Deserialize(Serialize(model)).TaskCollection.Single();
        }

        [Fact]
        public async Task TheFileFormat_IsTheElementOfTheTask_WithTheKindTheSettingsTheIndexAndTheCondition()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                var task = Task1("nfc.read-ndef", "<settings mode=\"text\"/>", "4");
                task.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                task.SelectedExecuteConditionTaskIndex = "3";
                model.TaskCollection.Add(task);

                var element = XDocument.Parse(Serialize(model)).Descendants("TaskCollection").Elements().Single();

                // The names of the elements are a promise to every project that was saved: they are never renamed.
                Assert.Equal("ExtensionTaskViewModel", (string?)element.Attribute(XName.Get("type", "http://www.w3.org/2001/XMLSchema-instance")));
                Assert.Equal(
                    new[] { "KindId", "Payload", "SelectedTaskDescription", "CurrentTaskIndex", "SelectedExecuteConditionTaskIndex", "SelectedExecuteConditionErrorLevel" }.OrderBy(name => name),
                    element.Elements().Select(e => e.Name.LocalName).OrderBy(name => name));
                Assert.Equal("nfc.read-ndef", (string?)element.Element("KindId"));
                Assert.Equal("<settings mode=\"text\"/>", (string?)element.Element("Payload"));
                Assert.Equal("4", (string?)element.Element("CurrentTaskIndex"));
                Assert.Equal("3", (string?)element.Element("SelectedExecuteConditionTaskIndex"));
                Assert.Equal("NoError", (string?)element.Element("SelectedExecuteConditionErrorLevel"));
            });
        }

        [Fact]
        public async Task WhatARunWrites_IsNotSaved()
        {
            await OnSta(() =>
            {
                var task = Task1();
                task.CurrentTaskErrorLevel = ERROR.TransportError;
                task.ExecutionState = TaskExecutionState.Completed;
                task.IsTaskCompletedSuccessfully = false;
                task.AttemptResults.Add(new TaskAttemptResult());
                task.Args = new System.Collections.Generic.Dictionary<string, string> { ["X"] = "secret-value" };
                task.AvailableTasks = new ObservableCollection<object>();
                var model = new ChipTaskHandlerModel();
                model.TaskCollection.Add(task);

                var xml = Serialize(model);

                Assert.DoesNotContain("secret-value", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("TransportError", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("AttemptResults", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("ExecutionState", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("IsTaskCompletedSuccessfully", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("AvailableTasks", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("SelectedTaskType", xml, StringComparison.Ordinal);
            });
        }

        [Fact]
        public async Task TheTask_IsLoadedAsItWasSaved()
        {
            await OnSta(() =>
            {
                var task = Task1("nfc.write-ndef", "<records><text lang=\"en\">Hello</text></records>", "7");
                task.SelectedExecuteConditionErrorLevel = ERROR.ProtocolConstraint;
                task.SelectedExecuteConditionTaskIndex = "6";

                var loaded = RoundTrip(task);

                Assert.Equal("nfc.write-ndef", loaded.KindId);
                Assert.Equal("<records><text lang=\"en\">Hello</text></records>", loaded.Payload);
                Assert.Equal("reads the tag", loaded.SelectedTaskDescription);
                Assert.Equal("7", loaded.CurrentTaskIndex);
                Assert.Equal(7, loaded.SelectedTaskIndexAsInt);
                Assert.Equal("6", loaded.SelectedExecuteConditionTaskIndex);
                Assert.Equal(6, loaded.SelectedExecuteConditionTaskIndexAsInt);
                Assert.Equal(ERROR.ProtocolConstraint, loaded.SelectedExecuteConditionErrorLevel);
                Assert.Equal("ext:nfc.write-ndef", loaded.SelectedTaskType);
                Assert.Equal(ERROR.Empty, loaded.CurrentTaskErrorLevel);
                Assert.Equal(TaskExecutionState.NotStarted, loaded.ExecutionState);
            });
        }

        [Theory]
        [InlineData("")]
        [InlineData("plain")]
        [InlineData("  leading and trailing  ")]
        [InlineData("<a b=\"c\">&amp; &lt;&gt;</a>")]
        [InlineData("]]>")]
        [InlineData("<![CDATA[not a section]]>")]
        [InlineData("tab\there")]
        [InlineData("line one\nline two")]
        [InlineData("umlaut äöü and € and \U0001F600")]
        [InlineData("{\"json\": [1, 2, 3]}")]
        public async Task ThePayload_IsLoadedExactlyAsItWasSaved(string payload)
        {
            await OnSta(() => Assert.Equal(payload, RoundTrip(Task1(payload: payload)).Payload));
        }

        [Theory]
        [InlineData("windows\r\nlines", "windows\nlines")]
        [InlineData("old mac\rlines", "old mac\nlines")]
        [InlineData("a\r\n\r\nb\r", "a\n\nb\n")]
        [InlineData("already\nunix", "already\nunix")]
        public async Task ALineBreak_IsKeptAsALineFeed_WhenItIsSet_SoThatTheSavedTextIsTheLoadedText(string given, string kept)
        {
            await OnSta(() =>
            {
                var task = Task1(payload: given);

                Assert.Equal(kept, task.Payload);
                Assert.Equal(kept, RoundTrip(task).Payload);
            });
        }

        [Theory]
        [InlineData(" ")]
        [InlineData("   ")]
        [InlineData("\t")]
        [InlineData("\n")]
        [InlineData(" \t\n ")]
        [InlineData("\r\n \r\n")]
        public async Task APayloadOfNothingButWhiteSpace_IsTheEmptyPayload_SoTheSavedTextIsTheLoadedText(string given)
        {
            await OnSta(() =>
            {
                var task = Task1(payload: given);

                // A reader of a project file does not keep the white space of an element that has nothing else.
                Assert.Equal(string.Empty, task.Payload);
                Assert.Equal(string.Empty, RoundTrip(task).Payload);
            });
        }

        [Theory]
        [InlineData("a ")]
        [InlineData(" a")]
        [InlineData("\u00A0")]
        [InlineData("\u2003")]
        public async Task WhiteSpaceThatIsPartOfAText_OrNoXmlWhiteSpaceAtAll_IsKept(string given)
        {
            await OnSta(() => Assert.Equal(given, RoundTrip(Task1(payload: given)).Payload));
        }

        [Fact]
        public async Task ThePayloadOfAHugeTask_IsLoadedExactly()
        {
            await OnSta(() =>
            {
                var payload = string.Concat(Enumerable.Repeat("0123456789 \n", 80_000));

                Assert.Equal(payload, RoundTrip(Task1(payload: payload)).Payload);
            });
        }

        [Theory]
        [InlineData("bell\u0007")]
        [InlineData("nul\u0000")]
        [InlineData("not a char ￾")]
        public async Task APayloadThatAProjectCannotKeep_IsRefused_AndTheOldOneStays(string payload)
        {
            await OnSta(() =>
            {
                var task = Task1(payload: "kept");

                Assert.Throws<ArgumentException>(() => task.Payload = payload);
                Assert.Equal("kept", task.Payload);
            });
        }

        [Fact]
        public async Task NoPayload_IsTheEmptyPayload()
        {
            await OnSta(() =>
            {
                var task = new ExtensionTaskViewModel { Payload = null! };

                Assert.Equal(string.Empty, task.Payload);
                Assert.Equal(string.Empty, new ExtensionTaskViewModel { KindId = null! }.KindId);
            });
        }

        [Fact]
        public async Task AProjectWithTasksOfSeveralKinds_KeepsTheirOrderAndTheirKinds()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                model.TaskCollection.Add(new MifareDesfireSetupViewModel { CurrentTaskIndex = "0", SelectedTaskType = TaskType_MifareDesfireTask.CreateApplication });
                model.TaskCollection.Add(Task1("nfc.write-ndef", "w", "1"));
                model.TaskCollection.Add(new CommonTaskViewModel { CurrentTaskIndex = "2" });
                model.TaskCollection.Add(Task1("nfc.read-ndef", "r", "3"));

                var loaded = Deserialize(Serialize(model)).TaskCollection;

                Assert.Equal(
                    new[] { typeof(MifareDesfireSetupViewModel), typeof(ExtensionTaskViewModel), typeof(CommonTaskViewModel), typeof(ExtensionTaskViewModel) },
                    loaded.Select(task => task.GetType()));
                Assert.Equal(new[] { "w", "r" }, loaded.OfType<ExtensionTaskViewModel>().Select(task => task.Payload));
            });
        }

        [Fact]
        public async Task TheRevision_IsTheSameAfterSavingLoadingAndSavingAgain_WhetherOrNotTheKindIsInstalled()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                model.TaskCollection.Add(Task1("nfc.write-ndef", "windows\r\nlines <&> ä", "1"));
                model.TaskCollection.Add(Task1("only.on.another.pc", "{\"x\":1}", "2"));
                var before = ProjectRevision.Compute(model);

                var loaded = Deserialize(Serialize(model));
                var again = Deserialize(Serialize(loaded));

                Assert.Equal(before, ProjectRevision.Compute(loaded));
                Assert.Equal(before, ProjectRevision.Compute(again));

                // What the registry knows is no part of it: the view model reads no extension.
                Assert.False(ExtensionTaskRegistry.Empty.IsAvailable("nfc.write-ndef"));
                Assert.Equal(before, ProjectRevision.Compute(loaded));
            });
        }

        [Fact]
        public async Task ChangingThePayloadOrTheKind_ChangesTheRevision_ButARunDoesNot()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                var task = Task1();
                model.TaskCollection.Add(task);
                var before = ProjectRevision.Compute(model);

                task.CurrentTaskErrorLevel = ERROR.TransportError;
                task.ExecutionState = TaskExecutionState.Completed;
                task.IsTaskCompletedSuccessfully = false;
                Assert.Equal(before, ProjectRevision.Compute(model));

                task.Payload = "<settings other=\"1\"/>";
                var afterPayload = ProjectRevision.Compute(model);
                Assert.NotEqual(before, afterPayload);

                task.KindId = "nfc.other";
                Assert.NotEqual(afterPayload, ProjectRevision.Compute(model));
            });
        }

        [Fact]
        public async Task AProjectWithoutTheTask_HasTheTextItAlwaysHad()
        {
            await OnSta(() =>
            {
                var model = new ChipTaskHandlerModel();
                model.TaskCollection.Add(new MifareDesfireSetupViewModel { CurrentTaskIndex = "0" });

                var xml = Serialize(model);

                Assert.DoesNotContain("ExtensionTaskViewModel", xml, StringComparison.Ordinal);
                Assert.DoesNotContain("KindId", xml, StringComparison.Ordinal);
            });
        }

        [Fact]
        public async Task TheProjectFile_WrittenAndReadByTheRealWriter_HoldsTheTaskAsItWas()
        {
            var manager = new ProjectManager(_root);
            var path = Path.Combine(NewScratchDirectory(), "extension-task.rfprj");
            var model = new ChipTaskHandlerModel();
            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                model.TaskCollection.Add(Task1("nfc.write-ndef", "<records>\r\n  <text>ä</text>\r\n</records>", "1"));
                model.TaskCollection.Add(Task1("only.on.another.pc", "kept", "2"));

                return Task.CompletedTask;
            });

            await StaTestRunner.RunOnStaThreadAsync(() =>
            {
                // What a person can type into the settings of a task, and what is left of it in the file.
                model.TaskCollection.Add(Task1("white.space", "   ", "3"));
                model.TaskCollection.Add(Task1("blank.lines", "\n\n", "4"));
                model.TaskCollection.Add(Task1("indented", "  <a>\n    <b/>\n  </a>  ", "5"));

                return Task.CompletedTask;
            });

            new DatabaseReaderWriter(manager).WriteDatabase(model, path, true);
            var (read, loaded) = await new DatabaseReaderWriter(manager).ReadProjectAsync(path);

            Assert.True(read.Success);
            var tasks = loaded!.TaskCollection.OfType<ExtensionTaskViewModel>().ToArray();
            Assert.Equal(new[] { string.Empty, string.Empty, "  <a>\n    <b/>\n  </a>  " }, tasks.Skip(2).Select(task => task.Payload));
            Assert.Equal(5, tasks.Length);
            Assert.Equal("nfc.write-ndef", tasks[0].KindId);
            Assert.Equal("<records>\n  <text>ä</text>\n</records>", tasks[0].Payload);
            Assert.Equal("only.on.another.pc", tasks[1].KindId);
            Assert.Equal("kept", tasks[1].Payload);
        }

        [Fact]
        public async Task TheIndexesAndTheCondition_AreCheckedAgainstTheTasksOfTheProject()
        {
            await OnSta(() =>
            {
                var first = Task1(index: "1");
                var second = Task1(index: "2");
                var collection = new ObservableCollection<object> { first, second };

                second.SelectedExecuteConditionErrorLevel = ERROR.NoError;
                second.SelectedExecuteConditionTaskIndex = "1";
                second.AvailableTasks = collection;

                Assert.True(second.IsValidSelectedTaskIndex);
                Assert.True(second.IsValidSelectedExecuteConditionTaskIndex);

                second.SelectedExecuteConditionTaskIndex = "9";
                Assert.False(second.IsValidSelectedExecuteConditionTaskIndex);

                second.CurrentTaskIndex = "1";
                Assert.False(second.IsValidSelectedTaskIndex);

                second.CurrentTaskIndex = "x";
                Assert.False(second.IsValidSelectedTaskIndex);
                Assert.Equal(0, second.SelectedTaskIndexAsInt);

                second.SelectedExecuteConditionErrorLevel = ERROR.Empty;
                Assert.True(second.IsValidSelectedExecuteConditionTaskIndex);
            });
        }

        [Fact]
        public async Task TheResultOfARun_IsTheFieldsTheLoopReads()
        {
            await OnSta(() =>
            {
                var task = Task1();
                var changed = new System.Collections.Generic.List<string?>();
                task.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

                task.IsTaskCompletedSuccessfully = true;
                task.IsTaskCompletedSuccessfully = true;
                task.KindId = "other";
                task.Payload = "p";

                Assert.Equal(1, changed.Count(name => name == nameof(ExtensionTaskViewModel.IsTaskCompletedSuccessfully)));
                Assert.Contains(nameof(ExtensionTaskViewModel.KindId), changed);
                Assert.Contains(nameof(ExtensionTaskViewModel.SelectedTaskType), changed);
                Assert.Contains(nameof(ExtensionTaskViewModel.Payload), changed);
                Assert.True(task.IsTaskCompletedSuccessfully);
            });
        }
    }
}
