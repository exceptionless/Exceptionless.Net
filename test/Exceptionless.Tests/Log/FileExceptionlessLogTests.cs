using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Exceptionless.Logging;
using Xunit;

namespace Exceptionless.Tests.Log {
    public class FileExceptionlessLogTests : FileExceptionlessLogTestBase {
        [Fact]
        public override void CanWriteToLogFile() {
            base.CanWriteToLogFile();
        }

        [Fact]
        public override void CheckSizeDoesNotFailIfLogIsMissing() {
            base.CheckSizeDoesNotFailIfLogIsMissing();
        }

        [Fact]
        public override Task LogFlushTimerWorks() {
            return base.LogFlushTimerWorks();
        }

        [Fact]
        public override void LogIsThreadSafe() {
            base.LogIsThreadSafe();
        }

        [Fact]
        public override void LogResetsAfter5mb() {
            base.LogResetsAfter5mb();
        }

        [Fact]
        public void Info_AfterAnEarlierTimerFlush_IsFlushedByTheTimerAgain() {
            // Arrange
            const string path = "flush-again.log";
            DeleteLog(path);
            using var log = new FileExceptionlessLog(path, append: false, flushDelay: TimeSpan.FromMilliseconds(20));
            log.Info("First");
            bool firstWasFlushed = SpinWait.SpinUntil(() => ReadWithoutBlockingWrites(path).Contains("First"), TimeSpan.FromSeconds(10));

            // Act
            log.Info("Second");
            bool secondWasFlushed = SpinWait.SpinUntil(() => ReadWithoutBlockingWrites(path).Contains("Second"), TimeSpan.FromSeconds(10));

            // Assert
            Assert.True(firstWasFlushed);
            Assert.True(secondWasFlushed);
        }

        /// <summary>
        /// GetFileContents prevents writes on Windows while it reads, and the log drops the entries of a flush that can't open the file.
        /// </summary>
        private static string ReadWithoutBlockingWrites(string path) {
            if (!File.Exists(path))
                return String.Empty;

            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
            return reader.ReadToEnd();
        }

        protected override FileExceptionlessLog GetLog(string filePath) {
            return new FileExceptionlessLog(filePath);
        }

        protected override bool LogExists(string path = LOG_FILE) {
            return File.Exists(Path.GetFullPath(path));
        }

        protected override void DeleteLog(string path = LOG_FILE) {
            if (LogExists(path))
                File.Delete(Path.GetFullPath(path));
        }
    }
}