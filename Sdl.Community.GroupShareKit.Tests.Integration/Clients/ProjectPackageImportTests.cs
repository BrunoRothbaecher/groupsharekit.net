using Sdl.Community.GroupShareKit.Clients;
using Sdl.Community.GroupShareKit.Exceptions;
using Sdl.Community.GroupShareKit.Models.Response;
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Xunit;
using Xunit.Abstractions;
using File = System.IO.File;

namespace Sdl.Community.GroupShareKit.Tests.Integration.Clients
{
    /// <summary>
    /// Integration tests for the package import (.sdlrpx) including the status query of the background task.
    ///
    /// Environment variables (in addition to the usual GROUPSHAREKIT_* variables):
    ///   GROUPSHAREKIT_RETURNPACKAGE_PATH       Path to a valid return package (.sdlrpx)
    ///   GROUPSHAREKIT_RETURNPACKAGE_PROJECTID  Guid of the GroupShare project the return package belongs to
    /// Without these variables the success test is skipped. The failure test then uses the most recent project.
    /// </summary>
    public class ProjectPackageImportTests
    {
        // Background task status values (GroupShare API)
        private const int StatusQueued = 1;
        private const int StatusInProgress = 2;
        private const int StatusCanceled = 4;
        private const int StatusFailed = 8;
        private const int StatusDone = 16;

        private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
        private static readonly TimeSpan PollTimeout = TimeSpan.FromMinutes(10);

        private readonly GroupShareClient _client = Helper.GsClient;
        private readonly ITestOutputHelper _output;

        public ProjectPackageImportTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [ReturnPackageFact]
        public async Task ImportValidReturnPackage_TaskFinishesWithDone()
        {
            var projectId = Guid.Parse(Helper.GetVariable("GROUPSHAREKIT_RETURNPACKAGE_PROJECTID"));
            var rawData = File.ReadAllBytes(Helper.GetVariable("GROUPSHAREKIT_RETURNPACKAGE_PATH"));

            var taskId = await _client.Project.ProjectPackageImport(projectId, rawData);
            Assert.NotEqual(Guid.Empty, taskId);

            var task = await WaitForImportTaskAsync(taskId);

            Assert.True(task.Status == StatusDone,
                $"Package import did not succeed. Status: {task.Status}, Error: {task.ErrorMessage} {task.ErrorDetails}");
            Assert.Equal(projectId, task.ReferenceId);
        }

        [Fact]
        public async Task ImportInvalidReturnPackage_ErrorIsReported()
        {
            var projectId = await GetProjectIdAsync();
            var rawData = CreateInvalidPackage();

            Guid taskId;
            try
            {
                taskId = await _client.Project.ProjectPackageImport(projectId, rawData);
            }
            catch (ApiException ex)
            {
                // Server rejected the package right away - the error is reported, which is fine.
                _output.WriteLine($"Import rejected immediately: {ex.StatusCode} {ex.Message}");
                return;
            }

            Assert.NotEqual(Guid.Empty, taskId);

            var task = await WaitForImportTaskAsync(taskId);
            _output.WriteLine($"Status: {task.Status}, Error: {task.ErrorMessage}, Details: {task.ErrorDetails}");

            Assert.Equal(StatusFailed, task.Status);
            Assert.False(string.IsNullOrWhiteSpace(task.ErrorMessage), "A failed import task should contain an error message.");
        }

        [Fact]
        public async Task ImportStatus_UnknownTaskId_ReturnsNull()
        {
            var task = await _client.Project.ProjectPackageImportStatus(Guid.NewGuid());

            Assert.Null(task);
        }

        /// <summary>
        /// Polls the background task until it is finished (Done, Failed or Canceled).
        /// </summary>
        private async Task<BackgroundTask> WaitForImportTaskAsync(Guid taskId)
        {
            var started = DateTime.Now;
            BackgroundTask task = null;

            while (DateTime.Now - started < PollTimeout)
            {
                await Task.Delay(PollInterval);

                task = await _client.Project.ProjectPackageImportStatus(taskId);
                if (task == null)
                {
                    // Task is not listed yet
                    continue;
                }

                _output.WriteLine($"{DateTime.Now:HH:mm:ss} Task {taskId}: status {task.Status}");

                if (task.Status == StatusDone || task.Status == StatusFailed || task.Status == StatusCanceled)
                {
                    return task;
                }

                Assert.True(task.Status == StatusQueued || task.Status == StatusInProgress,
                    $"Unexpected background task status: {task.Status}");
            }

            Assert.NotNull(task);
            throw new TimeoutException($"Package import task {taskId} did not finish within {PollTimeout.TotalMinutes} minutes (last status: {task.Status}).");
        }

        private async Task<Guid> GetProjectIdAsync()
        {
            var configured = Helper.GetVariable("GROUPSHAREKIT_RETURNPACKAGE_PROJECTID");
            if (!string.IsNullOrWhiteSpace(configured))
            {
                return Guid.Parse(configured);
            }

            var projects = await _client.Project.GetProject(new ProjectsRequest("/", true, 7) { Page = "0", Limit = "1" });
            var project = projects.Items.LastOrDefault();
            Assert.True(project != null, "No project found to run the package import test against.");

            return Guid.Parse(project.ProjectId);
        }

        /// <summary>
        /// Creates a valid zip archive that is not a valid return package.
        /// </summary>
        private static byte[] CreateInvalidPackage()
        {
            using (var stream = new MemoryStream())
            {
                using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, true))
                {
                    var entry = archive.CreateEntry("invalid.txt");
                    using (var writer = new StreamWriter(entry.Open(), Encoding.UTF8))
                    {
                        writer.Write("This is not a Trados return package.");
                    }
                }

                return stream.ToArray();
            }
        }
    }

    /// <summary>
    /// Fact that is skipped when no return package is configured.
    /// </summary>
    public sealed class ReturnPackageFactAttribute : FactAttribute
    {
        public ReturnPackageFactAttribute()
        {
            // Do not use Helper here: its static constructor logs in to GroupShare during test discovery.
            var path = GetVariable("GROUPSHAREKIT_RETURNPACKAGE_PATH");
            var projectId = GetVariable("GROUPSHAREKIT_RETURNPACKAGE_PROJECTID");

            if (string.IsNullOrWhiteSpace(path) || string.IsNullOrWhiteSpace(projectId))
            {
                Skip = "Set GROUPSHAREKIT_RETURNPACKAGE_PATH and GROUPSHAREKIT_RETURNPACKAGE_PROJECTID to run this test.";
            }
            else if (!File.Exists(path))
            {
                Skip = $"Return package not found: {path}";
            }
        }

        private static string GetVariable(string key)
        {
            return Environment.GetEnvironmentVariable(key) ??
                   Environment.GetEnvironmentVariable(key, EnvironmentVariableTarget.User);
        }
    }
}
