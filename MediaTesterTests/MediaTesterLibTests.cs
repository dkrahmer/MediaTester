using System;
using System.IO;
using System.Threading;
using KrahmerSoft.MediaTesterLib;
using Xunit;

namespace MediaTesterTests
{
	public class TokenTextTests
	{
		[Fact]
		public void ReplacesNamedTokens()
		{
			string template = "block {DataBlockIndex} at {DataByteIndex} of {MaxBytesToTest}";

			string result = TokenText.Format(template,
				"{DataBlockIndex}", "7",
				"{DataByteIndex}", "1,234",
				"{MaxBytesToTest}", "9,999");

			Assert.Equal("block 7 at 1,234 of 9,999", result);
		}

		[Fact]
		public void LeavesUnknownTokensAlone()
		{
			Assert.Equal("{Unknown} ok", TokenText.Format("{Unknown} ok", "{Known}", "x"));
		}

		[Fact]
		public void SubstitutesMissingValueWithEmptyText()
		{
			Assert.Equal("value: ", TokenText.Format("value: {Token}", "{Token}", null));
		}

		[Fact]
		public void FormatsCountsWithGroupSeparators()
		{
			Assert.Equal((1073741824L).ToString("n0"), TokenText.Count(1073741824L));
		}
	}

	public class ExceptionExtensionsTests
	{
		[Fact]
		public void FlattenWalksInnerExceptionsOutermostFirst()
		{
			var inner = new InvalidOperationException("inner");
			var outer = new Exception("outer", inner);

			var all = System.Linq.Enumerable.ToList(outer.Flatten());

			Assert.Equal(2, all.Count);
			Assert.Same(outer, all[0]);
			Assert.Same(inner, all[1]);
		}
	}

	public class TestDirectoryTests
	{
		[Fact]
		public void AppendsSubdirectoryWhenMissing()
		{
			string result = MediaTester.NormalizeTestDirectory(Path.Combine(Path.GetTempPath(), "media"));

			Assert.EndsWith(MediaTester.TempSubDirectoryName, result);
		}

		[Fact]
		public void DoesNotAppendSubdirectoryTwice()
		{
			string once = MediaTester.NormalizeTestDirectory(Path.Combine(Path.GetTempPath(), "media"));

			Assert.Equal(once, MediaTester.NormalizeTestDirectory(once));
			Assert.Equal(once, MediaTester.NormalizeTestDirectory(once + Path.DirectorySeparatorChar));
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("   ")]
		public void RejectsEmptyTarget(string? target)
		{
			Assert.Throws<ArgumentException>(() => MediaTester.NormalizeTestDirectory(target));
		}

		[Fact]
		public void HandlesWindowsDriveRoot()
		{
			if (!OperatingSystem.IsWindows())
				return;

			string result = MediaTester.NormalizeTestDirectory("D:");

			Assert.Equal(Path.Combine("D:\\", MediaTester.TempSubDirectoryName), result);
		}

		[Fact]
		public void HandlesTrailingSeparators()
		{
			string withSeparator = Path.Combine(Path.GetTempPath(), "media") + Path.DirectorySeparatorChar;

			Assert.Equal(MediaTester.NormalizeTestDirectory(Path.Combine(Path.GetTempPath(), "media")),
				MediaTester.NormalizeTestDirectory(withSeparator));
		}
	}

	public class DataBlockTests
	{
		[Fact]
		public void SameBlockIndexProducesSameBytes()
		{
			byte[] first = MediaTester.GenerateDataBlock(0, 0, 1024);
			byte[] second = MediaTester.GenerateDataBlock(0, 0, 1024);

			Assert.Equal(first, second);
		}

		[Fact]
		public void DifferentBlockIndexProducesDifferentBytes()
		{
			byte[] first = MediaTester.GenerateDataBlock(0, 0, 1024);
			byte[] second = MediaTester.GenerateDataBlock(0, 1, 1024);

			Assert.NotEqual(first, second);
		}

		[Fact]
		public void BlockIndexIsAbsoluteAcrossFiles()
		{
			// Block 0 of file 1 must equal the block at index DATA_BLOCKS_PER_FILE.
			byte[] firstOfSecondFile = MediaTester.GenerateDataBlock(1, 0, 512);
			byte[] sameData = MediaTester.GenerateDataBlock(0, MediaTester.DATA_BLOCKS_PER_FILE, 512);

			Assert.Equal(firstOfSecondFile, sameData);
		}

		[Fact]
		public void PartialBlockIsPrefixOfFullBlock()
		{
			byte[] full = MediaTester.GenerateDataBlock(0, 3, 4096);
			byte[] partial = MediaTester.GenerateDataBlock(0, 3, 1000);

			Assert.Equal(full.AsSpan(0, 1000).ToArray(), partial);
		}
	}

	public class OptionsTests
	{
		[Theory]
		[InlineData("")]
		[InlineData("null")]
		[InlineData("not json")]
		[InlineData("{\"MaxBytesToTest\":\"wrong type\"}")]
		public void DeserializeFallsBackToDefaults(string content)
		{
			string path = Path.Combine(Path.GetTempPath(), "MediaTesterOptions_" + Guid.NewGuid().ToString("N") + ".json");
			File.WriteAllText(path, content);
			try
			{
				Options options = Options.Deserialize(path);

				Assert.NotNull(options);
				Assert.True(options.StopProcessingOnFailure);
				Assert.Equal(-1, options.MaxBytesToTest);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[Fact]
		public void SerializeThenDeserializeRoundTrips()
		{
			string path = Path.Combine(Path.GetTempPath(), "MediaTesterOptions_" + Guid.NewGuid().ToString("N") + ".json");
			try
			{
				var original = new Options
				{
					TestDirectory = @"C:\temp\media",
					MaxBytesToTest = 12345,
					StopProcessingOnFailure = false,
					QuickTestAfterEachFile = false,
					LanguageCode = "de"
				};

				original.Serialize(path);
				Options loaded = Options.Deserialize(path);

				Assert.Equal(original.TestDirectory, loaded.TestDirectory);
				Assert.Equal(original.MaxBytesToTest, loaded.MaxBytesToTest);
				Assert.Equal(original.StopProcessingOnFailure, loaded.StopProcessingOnFailure);
				Assert.Equal(original.QuickTestAfterEachFile, loaded.QuickTestAfterEachFile);
				Assert.Equal(original.LanguageCode, loaded.LanguageCode);
			}
			finally
			{
				File.Delete(path);
			}
		}

		[Fact]
		public void DefaultConfigPathIsPerUser()
		{
			string expectedRoot = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

			Assert.EndsWith(Options.CONFIG_FILENAME, Options.DefaultConfigFilePath);
			if (!string.IsNullOrEmpty(expectedRoot))
				Assert.StartsWith(expectedRoot, Options.DefaultConfigFilePath);
		}
	}

	public class MediaTesterVerificationTests : IDisposable
	{
		private readonly string _testRoot;

		public MediaTesterVerificationTests()
		{
			_testRoot = Path.Combine(Path.GetTempPath(), "MediaTesterTests_" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(_testRoot);
		}

		public void Dispose()
		{
			try
			{
				Directory.Delete(_testRoot, true);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}

		private string WriteValidTestFile(int fileIndex = 0)
		{
			string directory = MediaTester.NormalizeTestDirectory(_testRoot);
			Directory.CreateDirectory(directory);

			var data = new byte[MediaTester.DATA_BLOCK_SIZE];
			for (int blockIndex = 0; blockIndex < 1; blockIndex++)
			{
				byte[] block = MediaTester.GenerateDataBlock(fileIndex, blockIndex, MediaTester.DATA_BLOCK_SIZE);
				Array.Copy(block, 0, data, blockIndex * MediaTester.DATA_BLOCK_SIZE, MediaTester.DATA_BLOCK_SIZE);
			}

			string path = Path.Combine(directory, (fileIndex + 1).ToString("D8") + "." + MediaTester.TEMP_FILE_EXTENSION);
			File.WriteAllBytes(path, data);
			return path;
		}

		private Options CreateOptions()
		{
			return new Options
			{
				TestDirectory = _testRoot,
				StopProcessingOnFailure = false,
				QuickTestAfterEachFile = true,
				RemoveTempDataFilesUponCompletion = false,
				SaveTestResultsFileToMedia = false
			};
		}

		[Fact]
		public void GenerateTestFilesWritesNoMoreThanTheRequestedBytes()
		{
			Options options = CreateOptions();
			options.QuickTestAfterEachFile = false;
			options.MaxBytesToTest = MediaTester.DATA_BLOCK_SIZE + 1024;
			var tester = new MediaTester(options);

			Assert.True(tester.GenerateTestFiles());

			// A request smaller than FILE_SIZE is a single file cut to the requested size,
			// not a whole 1 GiB file. The last block holds the 1024 byte remainder.
			Assert.Equal(options.MaxBytesToTest, tester.TotalGeneratedTestFileBytes);
			Assert.Equal(options.MaxBytesToTest, tester.TotalBytesWritten);

			FileInfo[] files = new DirectoryInfo(tester.GetTestDirectory()).GetFiles();
			Assert.Single(files);
			Assert.Equal(options.MaxBytesToTest, files[0].Length);

			Assert.True(tester.VerifyTestFiles());
			Assert.Equal(options.MaxBytesToTest, tester.TotalBytesVerified);
		}

		[Fact]
		public void GenerateTestFilesCountsOnlyTheRequestedBytesWhenTheDeviceIsFull()
		{
			Options options = CreateOptions();
			options.QuickTestAfterEachFile = false;

			// An earlier run left a full block on the device, and this run asks for less.
			string existingFilePath = WriteValidTestFile();
			options.MaxBytesToTest = MediaTester.DATA_BLOCK_SIZE / 2;
			var tester = new FullDeviceMediaTester(options);

			// The file cannot be written because the device reports no free space, so it is
			// reused; counting its old length would exceed MaxBytesToTest and make the
			// generated and verified byte counts disagree.
			Assert.True(tester.FullTest());
			Assert.True(tester.IsSuccess);

			Assert.Equal(options.MaxBytesToTest, tester.TotalGeneratedTestFileBytes);
			Assert.Equal(options.MaxBytesToTest, tester.TotalBytesWritten);
			Assert.Equal(options.MaxBytesToTest, new FileInfo(existingFilePath).Length);
			Assert.Equal(options.MaxBytesToTest, tester.TotalBytesVerified);
			Assert.Equal(0, tester.TotalBytesFailed);
		}

		[Fact]
		public void GenerateTestFilesSucceedsWithExistingDataWhenTheDeviceIsFull()
		{
			Options options = CreateOptions();
			options.QuickTestAfterEachFile = false;
			WriteValidTestFile();
			options.MaxBytesToTest = MediaTester.DATA_BLOCK_SIZE * 2;
			var tester = new FullDeviceMediaTester(options);

			// The device is full, so only the file left by the earlier run can be tested.
			// Verifying that data is still a real test and must pass.
			Assert.True(tester.FullTest());
			Assert.True(tester.IsSuccess);
			Assert.Equal(MediaTester.DATA_BLOCK_SIZE, tester.TotalGeneratedTestFileBytes);
			Assert.Equal(MediaTester.DATA_BLOCK_SIZE, tester.TotalBytesVerified);
		}

		[Fact]
		public void GenerateTestFilesFailsOnAFullDeviceWithNothingToVerify()
		{
			Options options = CreateOptions();
			options.QuickTestAfterEachFile = false;
			options.MaxBytesToTest = MediaTester.DATA_BLOCK_SIZE;
			var tester = new FullDeviceMediaTester(options);

			int exceptionsReported = 0;
			tester.OnException += (sender, exception) => exceptionsReported++;

			// Nothing can be written and there are no earlier test files, so the test
			// did no work at all and must not pass.
			Assert.False(tester.FullTest());
			Assert.False(tester.IsSuccess);
			Assert.Equal(1, exceptionsReported);
			Assert.Equal(0, tester.TotalGeneratedTestFileBytes);
			Assert.Equal(0, tester.TotalBytesWritten);
			Assert.Equal(0, tester.TotalBytesVerified);

			// No empty placeholder file or test directory is left behind.
			Assert.False(Directory.Exists(tester.GetTestDirectory()));
		}

		private sealed class FullDeviceMediaTester : MediaTester
		{
			public FullDeviceMediaTester(Options options) : base(options)
			{
			}

			protected override long GetFreeBytesForWriting()
			{
				return 0; // The device is full, but existing test files can still be read.
			}
		}

		[Fact]
		public void VerifyAcceptsValidData()
		{
			WriteValidTestFile();
			var tester = new MediaTester(CreateOptions());

			Assert.True(tester.VerifyTestFiles());
			Assert.True(tester.IsSuccess);
			Assert.Equal(MediaTester.DATA_BLOCK_SIZE, tester.TotalBytesVerified);
			Assert.Equal(0, tester.TotalBytesFailed);
			Assert.Equal(-1, tester.FirstFailingByteIndex);
		}

		[Fact]
		public void VerifyDetectsCorruptionAndReportsTheFirstFailingByte()
		{
			string path = WriteValidTestFile();
			var tester = new MediaTester(CreateOptions());

			// Writes are not buffered, so the data really is on disk.
			using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.ReadWrite))
			{
				stream.Seek(1000, SeekOrigin.Begin);
				stream.WriteByte(0xFF);
			}

			Assert.False(tester.VerifyTestFiles());
			Assert.False(tester.IsSuccess);
			Assert.Equal(1, tester.TotalBytesFailed);
			Assert.Equal(1000, tester.FirstFailingByteIndex);
		}

		[Fact]
		public void CancellationThrowsInsteadOfRunning()
		{
			WriteValidTestFile();
			using (var cancellation = new CancellationTokenSource())
			{
				cancellation.Cancel();
				var tester = new MediaTester(CreateOptions())
				{
					CancellationToken = cancellation.Token
				};

				Assert.Throws<OperationCanceledException>(() => tester.VerifyTestFiles());
			}
		}

		[Fact]
		public void RemoveTempDataFilesDeletesTheTestFiles()
		{
			WriteValidTestFile();
			WriteValidTestFile(1);
			var tester = new MediaTester(CreateOptions());

			int removed = tester.RemoveTempDataFiles();

			Assert.Equal(2, removed);
			Assert.False(Directory.Exists(tester.GetTestDirectory()));
		}

		[Fact]
		public void EmptyTargetIsRejectedBeforeTouchingTheDisk()
		{
			var tester = new MediaTester(new Options { TestDirectory = "" });

			Assert.Throws<ArgumentException>(() => tester.VerifyTestFiles());
		}
	}
}
