using KrahmerSoft.MediaTesterLib;
using System;
using System.Reflection;
using System.Threading;

namespace KrahmerSoft.MediaTesterCli
{
	internal static class Program
	{
		private const int ExitCodeSuccess = 0;
		private const int ExitCodeTestFailed = 1;
		private const int ExitCodeUsageError = 2;
		private const int ExitCodeInterrupted = 130;

		private static int Main(string[] args)
		{
			bool interactive = args == null || args.Length == 0;
			string testDirectory = interactive ? PromptForTestDirectory() : args[0];

			if (string.IsNullOrWhiteSpace(testDirectory))
			{
				Console.Error.WriteLine($"Usage: {Assembly.GetEntryAssembly().GetName().Name} <test directory>");
				return ExitCodeUsageError;
			}

			try
			{
				testDirectory = MediaTester.NormalizeTestDirectory(testDirectory);
			}
			catch (ArgumentException ex)
			{
				Console.Error.WriteLine(ex.Message);
				return ExitCodeUsageError;
			}

			Console.WriteLine();
			Console.WriteLine($"{Strings.BytesPerFile}: {MediaTester.FILE_SIZE:n0}");
			Console.WriteLine($"{Strings.DataBlockSize}: {MediaTester.DATA_BLOCK_SIZE:n0}");
			Console.WriteLine($"{Strings.BlocksPerFile}: {MediaTester.DATA_BLOCKS_PER_FILE:n0}");
			Console.WriteLine($"{Strings.WritingTempFilesTo}: {testDirectory}...");
			Console.WriteLine();

			var mediaTester = new MediaTester(testDirectory);
			mediaTester.AfterWriteBlock += AfterWriteBlock;
			mediaTester.AfterQuickTest += AfterQuickTest;
			mediaTester.AfterVerifyBlock += AfterVerifyBlock;
			mediaTester.OnException += OnMediaTesterException;

			bool result;
			using (var cancellation = new CancellationTokenSource())
			{
				ConsoleCancelEventHandler cancelHandler = (sender, e) =>
				{
					e.Cancel = true; // Let the library stop at the next block instead of killing the process
					cancellation.Cancel();
				};

				Console.CancelKeyPress += cancelHandler;
				mediaTester.CancellationToken = cancellation.Token;
				try
				{
					result = mediaTester.FullTest();
				}
				catch (OperationCanceledException)
				{
					Console.WriteLine();
					Console.WriteLine(Strings.TheTestWasAborted);
					return ExitCodeInterrupted;
				}
				finally
				{
					Console.CancelKeyPress -= cancelHandler;
				}
			}

			PrintSummary(mediaTester, result);

			if (interactive)
			{
				Console.WriteLine();
				Console.WriteLine(Strings.PressEnterToContinue);
				Console.ReadLine();
			}

			return result ? ExitCodeSuccess : ExitCodeTestFailed;
		}

		private static string PromptForTestDirectory()
		{
			Console.WriteLine();
			Console.WriteLine($"MediaTester CLI v{Assembly.GetEntryAssembly().GetName().Version} (lib v{Assembly.GetAssembly(typeof(MediaTester)).GetName().Version})");
			Console.WriteLine();
			Console.Write($"{Strings.EnterPathToTest}: ");

			return Console.ReadLine();
		}

		private static void PrintSummary(MediaTester mediaTester, bool result)
		{
			Console.WriteLine();
			Console.WriteLine(Strings.MediaTestSummary);
			Console.WriteLine("------------------------------------------------");
			Console.WriteLine($"{Strings.Result}: {(result ? Strings.Pass : Strings.Fail)}");
			Console.WriteLine($"{Strings.TempFilePath}: {mediaTester.Options.TestDirectory}");
			Console.WriteLine($"{Strings.TotalBytesAttempted}: {TokenText.Count(mediaTester.Options.MaxBytesToTest)}");

			if (!mediaTester.Options.StopProcessingOnFailure || mediaTester.TotalBytesVerified > 0)
				Console.WriteLine($"{Strings.VerifiedBytes}: {TokenText.Count(mediaTester.TotalBytesVerified)}");

			if (!mediaTester.Options.StopProcessingOnFailure || mediaTester.TotalBytesFailed > 0)
				Console.WriteLine($"{Strings.FailedBytes}: {TokenText.Count(mediaTester.TotalBytesFailed)}");

			if (mediaTester.FirstFailingByteIndex >= 0)
				Console.WriteLine($"{Strings.FirstFailingByteIndex}: {TokenText.Count(mediaTester.FirstFailingByteIndex)}{(mediaTester.Options.QuickFirstFailingByteMethod ? $" ({Strings.QuickMethod})" : string.Empty)}");

			if (!result)
			{
				// Output a big fail block
				Console.WriteLine();
				for (int i = 0; i < 20; i++)
				{
					Console.Write(i % 2 == 0 ? string.Empty : "   ");
					for (int j = 0; j < 15; j++)
					{
						Console.Write($"{Strings.FailExclaimation}  ");
					}
					Console.WriteLine();
				}
			}
		}

		private static void AfterWriteBlock(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, string testFilePath, long writeBytesPerSecond, int bytesWritten, int bytesFailedWrite)
		{
			string byteIndex = FormatByteIndex(mediaTester, absoluteDataByteIndex);
			string percent = TokenText.Percent(mediaTester.ProgressPercent);

			if (bytesFailedWrite == 0)
			{
				string wroteBlock = TokenText.Format(Strings.SuccessfullyWroteBlock, "{DataBlockIndex}", TokenText.Count(absoluteDataBlockIndex));
				WriteLog(mediaTester, $"{wroteBlock}. {byteIndex} {TokenText.Count(writeBytesPerSecond)} {Strings.BytesPerSecond} ({percent}%)");
			}
			else
			{
				string failedBlock = TokenText.Format(Strings.FailedWritingBlock, "{DataBlockIndex}", TokenText.Count(absoluteDataBlockIndex));
				WriteLog(mediaTester, $"{failedBlock} {byteIndex} ({percent}%)");
			}
		}

		private static void AfterVerifyBlock(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, string testFilePath, long readBytesPerSecond, int bytesVerified, int bytesFailed, long verifyBytesPerSecond)
		{
			WriteVerifyLog(mediaTester, absoluteDataBlockIndex, absoluteDataByteIndex, readBytesPerSecond, bytesFailed, false);
		}

		private static void AfterQuickTest(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, string testFilePath, long readBytesPerSecond, int bytesVerified, int bytesFailed, long verifyBytesPerSecond)
		{
			WriteVerifyLog(mediaTester, absoluteDataBlockIndex, absoluteDataByteIndex, readBytesPerSecond, bytesFailed, true);
		}

		private static void WriteVerifyLog(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, long readBytesPerSecond, int bytesFailed, bool isQuickTest)
		{
			string blockMessage = TokenText.Format(
				bytesFailed == 0
					? (isQuickTest ? Strings.VerifiedQuickTestBlock : Strings.VerifiedBlock)
					: (isQuickTest ? Strings.FailedQuickTestBlock : Strings.FailedBlock),
				"{DataBlockIndex}", TokenText.Count(absoluteDataBlockIndex));

			string speed = isQuickTest ? string.Empty : $"{TokenText.Count(readBytesPerSecond)} {Strings.BytesPerSecond} ";

			WriteLog(mediaTester, $"{blockMessage} {FormatByteIndex(mediaTester, absoluteDataByteIndex)} {speed}({TokenText.Percent(mediaTester.ProgressPercent)}%)");
		}

		private static string FormatByteIndex(MediaTester mediaTester, long absoluteDataByteIndex)
		{
			return TokenText.Format(Strings.ByteIndexOfTotal,
				"{DataByteIndex}", TokenText.Count(absoluteDataByteIndex),
				"{MaxBytesToTest}", TokenText.Count(mediaTester.Options.MaxBytesToTest));
		}

		private static void OnMediaTesterException(MediaTester mediaTester, Exception exception)
		{
			foreach (Exception innerException in exception.Flatten())
				WriteLog(mediaTester, innerException.Message);
		}

		private static void WriteLog(MediaTester mediaTester, string message)
		{
			string finalMessage = (mediaTester.IsSuccess ? Strings.NoErrors : Strings.FailuresExclaimation) + " - " + message;
			Console.WriteLine(finalMessage);
		}
	}
}
