using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace KrahmerSoft.MediaTesterLib
{
	public delegate void WriteBlockCompleteHandler(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, string testFilePath, long writeBytesPerSecond, int bytesWritten, int bytesFailedWrite);
	public delegate void VerifyBlockCompleteHandler(MediaTester mediaTester, long absoluteDataBlockIndex, long absoluteDataByteIndex, string testFilePath, long readBytesPerSecond, int bytesVerified, int bytesFailed, long verifyBytesPerSecond);
	public delegate void ExceptionHandler(MediaTester mediaTester, Exception exception);

	public class MediaTester
	{
		// FILE_FLAG_NO_BUFFERING only exists on Windows; on other platforms it is ignored
		// by the runtime, so only set it where it means something.
		private static readonly FileOptions NoBuffering = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
			? (FileOptions) 0x20000000
			: FileOptions.None;

		public const int DATA_BLOCK_SIZE = 8 * 1024 * 1024;
		public const int DATA_BLOCKS_PER_FILE = 128; // 1 GiB == 1024 * 1024 * 1024 == 1,073,741,824
		public const int FILE_SIZE = DATA_BLOCK_SIZE * DATA_BLOCKS_PER_FILE;
		public const string TempSubDirectoryName = "MediaTester";
		public const string TEMP_FILE_EXTENSION = "MediaTester";

		public event WriteBlockCompleteHandler AfterWriteBlock;
		public event VerifyBlockCompleteHandler AfterQuickTest;
		public event VerifyBlockCompleteHandler AfterVerifyBlock;
		public event ExceptionHandler OnException;

		private bool _isBatchMode = false;
		private Options _options;
		private decimal _averageVerifyBytesPerSecond;
		private long _totalVerifySpeedSamples;
		private readonly object _stateLock = new object();
		private decimal _progressPercent;
		private byte[] _readBuffer = new byte[0];
		private byte[] _knownGoodBuffer = new byte[0];
		private byte[] _writeBuffer = new byte[0];

		public Options Options
		{
			get
			{
				if (_options == null)
				{
					_options = new Options();
				}
				return _options;
			}
			set
			{
				_options = value;
			}
		}

		/// <summary>
		/// Cancels the running test cooperatively. The library checks it between data
		/// blocks and throws <see cref="OperationCanceledException"/> when it is set, which
		/// lets the caller stop without aborting a thread that holds a file handle.
		/// </summary>
		public CancellationToken CancellationToken { get; set; } = CancellationToken.None;

		public bool IsSuccess { get; protected set; } = true;

		public decimal ProgressPercent
		{
			get { lock (_stateLock) { return _progressPercent; } }
			protected set { lock (_stateLock) { _progressPercent = value; } }
		}

		public long TotalBytesWritten { get; protected set; }
		public long TotalBytesVerified { get; protected set; }
		public long TotalBytesFailed { get; protected set; }
		public long TotalGeneratedTestFileBytes { get; protected set; }
		public long FirstFailingByteIndex { get; protected set; } = -1;

		public MediaTester(Options options)
		{
			Options = options ?? new Options();
		}

		public MediaTester(string testDirectory)
		{
			Options.TestDirectory = testDirectory;
		}

		public bool FullTest()
		{
			_isBatchMode = true;

			try
			{
				bool success = GenerateTestFiles();
				if (Options.StopProcessingOnFailure && !success && Options.QuickFirstFailingByteMethod)
					return success;

				success = VerifyTestFiles();
				if (Options.StopProcessingOnFailure && !success)
					return success;

				if (TotalGeneratedTestFileBytes != TotalBytesVerified)
				{
					success = false;
					IsSuccess = false;
					string message = TokenText.Format(Strings.TotalBytesVerifiedMismatch,
						"{TotalGeneratedTestFileBytes}", TokenText.Count(TotalGeneratedTestFileBytes),
						"{TotalBytesVerified}", TokenText.Count(TotalBytesVerified));
					OnException?.Invoke(this, new Exception(message));
				}
				if (Options.StopProcessingOnFailure && !success)
					return success;

				return IsSuccess;
			}
			finally
			{
				_isBatchMode = false;
			}
		}

		public bool GenerateTestFiles()
		{
			IsSuccess = true;
			TotalGeneratedTestFileBytes = 0;
			try
			{
				if (Options.MaxBytesToTest < 0)
				{
					Options.MaxBytesToTest = GetAvailableBytes();
				}

				for (int testFileIndex = 0; TotalGeneratedTestFileBytes < Options.MaxBytesToTest; testFileIndex++)
				{
					CancellationToken.ThrowIfCancellationRequested();

					// Never write past the requested size: only the last file gets a partial block
					// count, so testing 100 MB no longer writes a full 1 GiB file.
					long remainingBytes = Options.MaxBytesToTest - TotalGeneratedTestFileBytes;
					int testFileSize = remainingBytes > FILE_SIZE ? FILE_SIZE : (int) remainingBytes;
					string testFilePath = GenerateTestFile(testFileIndex, testFileSize, out int actualTestFileSize);
					TotalGeneratedTestFileBytes += actualTestFileSize;
					if (actualTestFileSize <= 0)
						break; // The device has no room left, so there is nothing more to generate.
					if (Options.QuickTestAfterEachFile && testFilePath != null)
					{
						int checkIndex = 0;
						long absoluteDataBlockIndex = GetAbsoluteDataBlockIndex(testFileIndex, checkIndex);
						long absoluteDataByteIndex = GetAbsoluteDataByteIndex(testFileIndex, checkIndex);
						SetProgressPercent((100M * ((decimal) absoluteDataByteIndex + (decimal) DATA_BLOCK_SIZE)) / (decimal) Options.MaxBytesToTest, 1);
						bool success = VerifyTestFileDataBlock(testFileIndex, testFilePath, checkIndex, out int bytesVerified, out int bytesFailed, out long readBytesPerSecond);
						IsSuccess &= success;
						AfterQuickTest?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, readBytesPerSecond, bytesVerified, bytesFailed, 0);
						if (bytesFailed > 0 && Options.QuickFirstFailingByteMethod)
						{
							success = false;
							VerifyTestFile(testFileIndex, testFilePath, out bytesVerified, out bytesFailed);
						}

						if (success)
						{
							checkIndex = GetLastDataBlockIndex(actualTestFileSize);
							absoluteDataBlockIndex = GetAbsoluteDataBlockIndex(testFileIndex, checkIndex);
							absoluteDataByteIndex = GetAbsoluteDataByteIndex(testFileIndex, checkIndex);
							SetProgressPercent((100M * ((decimal) absoluteDataByteIndex + (decimal) DATA_BLOCK_SIZE)) / (decimal) Options.MaxBytesToTest, 1);
							success = VerifyTestFileDataBlock(testFileIndex, testFilePath, checkIndex, out bytesVerified, out bytesFailed, out readBytesPerSecond);
							IsSuccess &= success;
							AfterQuickTest?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, readBytesPerSecond, bytesVerified, bytesFailed, 0);
							if (bytesFailed > 0 && Options.QuickFirstFailingByteMethod)
							{
								success = false;
								VerifyTestFile(testFileIndex, testFilePath, out bytesVerified, out bytesFailed);
							}
						}

						if (Options.StopProcessingOnFailure && !success)
							return success;
					}
				}

				if (TotalGeneratedTestFileBytes == 0)
				{
					// Nothing was written and there is no earlier data to verify, so the test
					// did no work at all. A media test that tested nothing must not pass.
					IsSuccess = false;
					OnException?.Invoke(this, new Exception(Strings.NotEnoughFreeSpaceToWriteTestFiles));
					return false;
				}

				return IsSuccess;
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex)
			{
				IsSuccess = false;
				OnException?.Invoke(this, new Exception(Strings.UnexpectedExceptionWhileWriting, ex));
				return false;
			}
		}

		private string GenerateTestFile(int testFileIndex, int testFileSize, out int actualTestFileSize)
		{
			long freeSpace = GetFreeBytesForWriting();
			actualTestFileSize = testFileSize;
			if (actualTestFileSize > freeSpace)
				actualTestFileSize = (int) freeSpace;

			string testFilePath = GetTestFilePath(testFileIndex);
			bool testFileExists = File.Exists(testFilePath);

			if (actualTestFileSize == 0 && !testFileExists)
			{
				// The device is full and this file does not exist yet, so there is nothing
				// to write or verify here. Leave no empty placeholder file behind.
				return null;
			}

			Directory.CreateDirectory(GetTestDirectory());

			if (testFileExists)
			{
				var fileInfo = new FileInfo(testFilePath);
				if (fileInfo.Length == actualTestFileSize)
				{
					// The file is already the size this run needs. Leaving in place.
					TotalBytesWritten += fileInfo.Length;
					return testFilePath;
				}

				if (actualTestFileSize == 0)
				{
					// The device is full: nothing can be written, but the existing data
					// can still be verified. Shrink an oversized file so it holds exactly
					// the bytes this run would have written; shrinking needs no free space,
					// and it keeps the generated and verified byte counts equal.
					if (fileInfo.Length > testFileSize)
					{
						using (var file = new FileStream(testFilePath, FileMode.Open, FileAccess.Write, FileShare.Read))
							file.SetLength(testFileSize);

						fileInfo.Refresh();
					}

					actualTestFileSize = (int) fileInfo.Length;
					TotalBytesWritten += fileInfo.Length;
					return testFilePath;
				}

				// Any other size is replaced below so the file matches this run's size.
			}

			try
			{
				// Create file and write
				using (var file = new FileStream(testFilePath, FileMode.Create, FileAccess.Write, FileShare.Read, DATA_BLOCK_SIZE,
					NoBuffering | FileOptions.WriteThrough))
				using (var fileWriter = new BinaryWriter(file))
				{
					// Check if the free space changed after creating the file
					freeSpace = GetFreeBytesForWriting();
					if (actualTestFileSize > freeSpace)
						actualTestFileSize = (int) freeSpace; // Adding a directory or file to the FAT can decrease available space.

					long lastWriteBytesPerSecond = 0;
					int lastDataBlockIndex = GetLastDataBlockIndex(actualTestFileSize);
					for (int dataBlockIndex = 0; dataBlockIndex <= lastDataBlockIndex; dataBlockIndex++)
					{
						CancellationToken.ThrowIfCancellationRequested();

						int dataBlockSize = (dataBlockIndex == lastDataBlockIndex && actualTestFileSize % DATA_BLOCK_SIZE != 0)
							? (int) (actualTestFileSize % DATA_BLOCK_SIZE) : DATA_BLOCK_SIZE;
						long absoluteDataBlockIndex = GetAbsoluteDataBlockIndex(testFileIndex, dataBlockIndex);
						long absoluteDataByteIndex = GetAbsoluteDataByteIndex(testFileIndex, dataBlockIndex);

						try
						{
							byte[] dataBlock = FillDataBlock(testFileIndex, dataBlockIndex, dataBlockSize);

							var stopwatch = new Stopwatch();
							stopwatch.Start();
							fileWriter.Write(dataBlock, 0, dataBlockSize);
							fileWriter.Flush(); // Force the data to finish writing to the device
							file.Flush(true);   // Clear all intermediate file buffers (OS I/O cache, etc)
							stopwatch.Stop();
							long writeBytesPerSecond;
							if (dataBlockSize == DATA_BLOCK_SIZE)
							{
								writeBytesPerSecond = ToBytesPerSecond(dataBlockSize, stopwatch);
								lastWriteBytesPerSecond = writeBytesPerSecond;
							}
							else
							{
								writeBytesPerSecond = lastWriteBytesPerSecond; // prevent an artificial rate spike on the last block
							}

							TotalBytesWritten += dataBlockSize;
							SetProgressPercent((100M * ((decimal) absoluteDataByteIndex + (decimal) dataBlockSize)) / (decimal) Options.MaxBytesToTest, 1);
							AfterWriteBlock?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, writeBytesPerSecond, dataBlockSize, 0);
						}
						catch (OperationCanceledException)
						{
							throw;
						}
						catch (Exception ex)
						{
							IsSuccess = false;
							AfterWriteBlock?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, 0, 0, dataBlockSize);
							OnException?.Invoke(this, new Exception(TokenText.Format(Strings.UnableToWriteBlockToFile, "{testFilePath}", testFilePath), ex));
							return testFilePath;
						}
					}
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex)
			{
				string failedTestFilePath = testFilePath;
				testFilePath = null;
				IsSuccess = false;
				OnException?.Invoke(this, new Exception(TokenText.Format(Strings.UnableToOpenFileForWriting, "{testFilePath}", failedTestFilePath), ex));
			}

			return testFilePath;
		}

		public int RemoveTempDataFiles(int filesToRemove = int.MaxValue)
		{
			var testFiles = EnumerateTestFiles().ToList();

			// Delete files in reverse order
			int filesRemoved = 0;
			for (int testFileIndex = testFiles.Count - 1; testFileIndex >= 0 && filesRemoved < filesToRemove; testFileIndex--)
			{
				CancellationToken.ThrowIfCancellationRequested();

				File.Delete(testFiles[testFileIndex]);
				filesRemoved++;
			}

			string testDirectory = GetTestDirectory();
			if (Directory.Exists(testDirectory)
				&& Directory.EnumerateFiles(testDirectory).FirstOrDefault() == null
				&& Directory.EnumerateDirectories(testDirectory).FirstOrDefault() == null)
				Directory.Delete(testDirectory); // Delete empty directory

			return filesRemoved;
		}

		public string GetTestDirectory()
		{
			return NormalizeTestDirectory(Options.TestDirectory);
		}

		/// <summary>
		/// Returns the directory the test data is written to, appending
		/// <see cref="TempSubDirectoryName"/> when it is not already present.
		/// Handles both Windows and Unix separators.
		/// </summary>
		public static string NormalizeTestDirectory(string testDirectory)
		{
			if (string.IsNullOrWhiteSpace(testDirectory))
				throw new ArgumentException(Strings.TestDirectoryRequired, nameof(testDirectory));

			string trimmed = testDirectory.TrimEnd('\\', '/');
			if (trimmed.Length == 0)
			{
				// Preserve a bare root ("/" or "\")
				trimmed = testDirectory.Substring(0, 1);
			}
			else if (trimmed.Length == 2 && trimmed[1] == ':')
			{
				trimmed += Path.DirectorySeparatorChar; // "C:" is not a usable directory
			}

			if (trimmed.EndsWith(TempSubDirectoryName, StringComparison.Ordinal))
				return trimmed;

			return Path.Combine(trimmed, TempSubDirectoryName);
		}

		public static long GetAvailableBytes(string directory, bool actual = false)
		{
			return GetAvailableBytes(directory, out _, actual: actual);
		}

		public static long GetAvailableBytes(string directory, out long totalSize, bool actual = false)
		{
			DriveInfo driveInfo = GetDriveInfo(directory);
			totalSize = driveInfo.TotalSize;
			long freeSpace = driveInfo.AvailableFreeSpace;
			if (actual)
				return freeSpace;

			int skippedFiles = 0;

			// Add the space taken by existing TestMedia files
			for (int testFileIndex = 0; skippedFiles < 100; testFileIndex++)
			{
				string testFilePath = GetTestFilePath(directory, testFileIndex);
				if (!File.Exists(testFilePath))
				{
					skippedFiles++;
					continue;
				}
				var fileInfo = new FileInfo(testFilePath);

				freeSpace += fileInfo.Length;
			}

			return freeSpace;
		}

		private static DriveInfo GetDriveInfo(string directory)
		{
			try
			{
				return new DriveInfo(directory);
			}
			catch (ArgumentException)
			{
				// Relative paths and network shares are not drive names; resolve the root.
				string root = Path.GetPathRoot(Path.GetFullPath(directory));
				if (string.IsNullOrEmpty(root))
					throw;

				return new DriveInfo(root);
			}
		}

		private long GetAvailableBytes(bool actual = false)
		{
			return GetAvailableBytes(GetTestDirectory(), out _, actual: actual);
		}

		/// <summary>
		/// The number of bytes the target device currently reports as free. Virtual so a
		/// test can simulate a full device instead of needing a real one.
		/// </summary>
		protected virtual long GetFreeBytesForWriting()
		{
			return GetAvailableBytes(actual: true);
		}

		private int GetLastDataBlockIndex(int testFileSize)
		{
			return ((testFileSize + DATA_BLOCK_SIZE - 1) / DATA_BLOCK_SIZE) - 1;
		}

		public bool VerifyTestFiles()
		{
			TotalBytesVerified = 0;
			TotalBytesFailed = 0;

			if (!_isBatchMode)
				IsSuccess = true;

			bool allFilesSuccess = true;
			if (Options.MaxBytesToTest < 0)
				Options.MaxBytesToTest = GetTotalDataFileBytes();

			int testFileIndex = 0;
			foreach (string testFilePath in EnumerateTestFiles())
			{
				CancellationToken.ThrowIfCancellationRequested();

				bool success = VerifyTestFile(testFileIndex, testFilePath, out int bytesVerified, out int bytesFailed, true);
				testFileIndex++;
				allFilesSuccess &= success;
				IsSuccess &= success;

				if (Options.StopProcessingOnFailure && !success)
					return success;

				if (TotalBytesVerified + TotalBytesFailed >= Options.MaxBytesToTest)
					return allFilesSuccess && success; // The requested number of bytes has been verified
			}

			return allFilesSuccess;
		}

		private bool VerifyTestFile(int testFileIndex, string testFilePath, out int bytesVerified, out int bytesFailed, bool updateTotalBytes = false)
		{
			bool success = true;
			bytesVerified = 0;
			bytesFailed = 0;

			try
			{
				using (var fileReader = new FileStream(testFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, DATA_BLOCK_SIZE,
					NoBuffering | FileOptions.SequentialScan))
				{
					long lastReadBytesPerSecond = 0;
					int lastDataBlockIndex = GetLastDataBlockIndex((int) fileReader.Length);
					var stopwatch = new Stopwatch();
					stopwatch.Start();
					double lastElapsedSeconds = 0;
					for (int dataBlockIndex = 0; dataBlockIndex <= lastDataBlockIndex; dataBlockIndex++)
					{
						CancellationToken.ThrowIfCancellationRequested();

						long absoluteDataBlockIndex = GetAbsoluteDataBlockIndex(testFileIndex, dataBlockIndex);
						long absoluteDataByteIndex = GetAbsoluteDataByteIndex(testFileIndex, dataBlockIndex);
						try
						{
							bool blockSuccess = VerifyTestFileDataBlock(fileReader, testFileIndex, dataBlockIndex, out int blockBytesVerified, out int blockBytesFailed, out long readBytesPerSecond);
							success &= blockSuccess;
							IsSuccess &= success;
							bytesVerified += blockBytesVerified;
							bytesFailed += blockBytesFailed;
							if (updateTotalBytes)
							{
								TotalBytesVerified += blockBytesVerified;
								TotalBytesFailed += blockBytesFailed;
							}

							int dataBlockSize = blockBytesVerified + blockBytesFailed;
							SetProgressPercent((100M * ((decimal) absoluteDataByteIndex + (decimal) dataBlockSize)) / (decimal) Options.MaxBytesToTest, 2);

							if (dataBlockSize == DATA_BLOCK_SIZE)
							{
								lastReadBytesPerSecond = readBytesPerSecond;
							}
							else
							{
								readBytesPerSecond = lastReadBytesPerSecond; // prevent an artificial rate spike on the last block
							}

							double elapsedSeconds = stopwatch.Elapsed.TotalSeconds;
							double blockSeconds = elapsedSeconds - lastElapsedSeconds;
							long verifyBytesPerSecond = blockSeconds <= 0.0001 ? 0 : (long) ((double) dataBlockSize / blockSeconds);
							Helpers.UpdateAverage(ref _averageVerifyBytesPerSecond, ref _totalVerifySpeedSamples, ref verifyBytesPerSecond);

							AfterVerifyBlock?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, readBytesPerSecond, blockBytesVerified, blockBytesFailed, (long) _averageVerifyBytesPerSecond);
							lastElapsedSeconds = elapsedSeconds;
						}
						catch (OperationCanceledException)
						{
							throw;
						}
						catch (Exception ex)
						{
							OnException?.Invoke(this, new Exception(TokenText.Format(Strings.UnableToReadFileBlock, "{testFilePath}", testFilePath), ex));
							success = false;
							IsSuccess &= success;
							long exceptionBlockBytesFailed = fileReader.Length - (dataBlockIndex * DATA_BLOCK_SIZE);
							if (exceptionBlockBytesFailed > DATA_BLOCK_SIZE)
								exceptionBlockBytesFailed = DATA_BLOCK_SIZE;

							AfterVerifyBlock?.Invoke(this, absoluteDataBlockIndex, absoluteDataByteIndex, testFilePath, 0, 0, (int) exceptionBlockBytesFailed, 0);
						}

						if (Options.StopProcessingOnFailure && !success)
							return success;

						if (updateTotalBytes)
						{
							if (TotalBytesVerified + TotalBytesFailed >= Options.MaxBytesToTest)
								return success; // The requested number of bytes has been verified
						}
					}
					stopwatch.Stop();
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch (Exception ex)
			{
				OnException?.Invoke(this, new Exception(TokenText.Format(Strings.UnableToOpenFileForReading, "{testFilePath}", testFilePath), ex));
				success = false;
				IsSuccess &= success;
			}

			return success;
		}

		private const int BatchPhaseCount = 2;
		private void SetProgressPercent(decimal percent, int batchPhaseNumber)
		{
			if (_isBatchMode)
				percent = (percent / (decimal) BatchPhaseCount) + (100M * (decimal) (batchPhaseNumber - 1) / (decimal) BatchPhaseCount);

			if (percent < 0)
				percent = 0;
			else if (percent > 100)
				percent = 100;

			ProgressPercent = percent;
		}

		private bool VerifyTestFileDataBlock(int fileIndex, int dataBlockIndex, out int bytesVerified, out int bytesFailed, out long readBytesPerSecond)
		{
			return VerifyTestFileDataBlock(fileIndex, GetTestFilePath(fileIndex), dataBlockIndex, out bytesVerified, out bytesFailed, out readBytesPerSecond);
		}

		private bool VerifyTestFileDataBlock(int testFileIndex, string testFilePath, int dataBlockIndex, out int bytesVerified, out int bytesFailed, out long readBytesPerSecond)
		{
			using (var file = File.OpenRead(testFilePath))
			{
				return VerifyTestFileDataBlock(file, testFileIndex, dataBlockIndex, out bytesVerified, out bytesFailed, out readBytesPerSecond);
			}
		}

		private bool VerifyTestFileDataBlock(FileStream fileReader, int fileIndex, int dataBlockIndex, out int bytesVerified, out int bytesFailed, out long readBytesPerSecond)
		{
			int readBytes = ReadDataBlock(fileReader, dataBlockIndex, out readBytesPerSecond);
			return VerifyDataBlock(_readBuffer, readBytes, fileIndex, dataBlockIndex, out bytesVerified, out bytesFailed);
		}

		/// <summary>
		/// Reads one data block into the shared read buffer and returns the number of
		/// bytes actually read (which can be short on the last block).
		/// </summary>
		private int ReadDataBlock(FileStream fileReader, int dataBlockIndex, out long readBytesPerSecond)
		{
			int dataBlockStartIndex = dataBlockIndex * DATA_BLOCK_SIZE;
			long dataBlockSize = fileReader.Length - dataBlockStartIndex;
			if (dataBlockSize > DATA_BLOCK_SIZE)
				dataBlockSize = DATA_BLOCK_SIZE;

			int size = (int) dataBlockSize;
			EnsureCapacity(ref _readBuffer, size);

			if (fileReader.Position != dataBlockStartIndex)
				fileReader.Seek(dataBlockStartIndex, SeekOrigin.Begin);

			var stopwatch = new Stopwatch();
			stopwatch.Start();
			int readBytes = fileReader.Read(_readBuffer, 0, size);
			stopwatch.Stop();
			readBytesPerSecond = ToBytesPerSecond(readBytes, stopwatch);

			return readBytes;
		}

		private bool VerifyDataBlock(byte[] dataBlock, int length, int fileIndex, int dataBlockIndex, out int bytesVerified, out int bytesFailed)
		{
			bytesVerified = 0;
			bytesFailed = 0;

			EnsureCapacity(ref _knownGoodBuffer, length);
			long absoluteDataByteIndex = GetAbsoluteDataByteIndex(fileIndex, dataBlockIndex);
			FillDataBlock(_knownGoodBuffer, length, GetAbsoluteDataBlockIndex(fileIndex, dataBlockIndex));

			for (int i = 0; i < length; i++)
			{
				if (dataBlock[i] == _knownGoodBuffer[i])
				{
					bytesVerified++;
				}
				else
				{
					bytesFailed++;
					SetFirstFailingByteIndex(absoluteDataByteIndex + i);
				}
			}

			return bytesFailed == 0;
		}

		private void SetFirstFailingByteIndex(long failingByteIndex)
		{
			if (FirstFailingByteIndex > failingByteIndex || FirstFailingByteIndex < 0)
			{
				FirstFailingByteIndex = failingByteIndex;
			}
		}

		private string GetTestFilePath(int fileIndex)
		{
			return GetTestFilePath(GetTestDirectory(), fileIndex);
		}

		private static string GetTestFilePath(string testDirectory, int fileIndex)
		{
			return Path.Combine(testDirectory, (fileIndex + 1).ToString("D8") + $".{TEMP_FILE_EXTENSION}");
		}

		private IEnumerable<string> EnumerateTestFiles()
		{
			for (int testFileIndex = 0; ; testFileIndex++)
			{
				string testFilePath = GetTestFilePath(testFileIndex);
				if (!File.Exists(testFilePath))
					yield break;

				yield return testFilePath;
			}
		}

		private long GetTotalDataFileBytes()
		{
			long totalBytes = 0;
			foreach (string testFilePath in EnumerateTestFiles())
			{
				totalBytes += new FileInfo(testFilePath).Length;
			}

			return totalBytes;
		}

		private static long GetAbsoluteDataBlockIndex(int fileIndex, int fileDataBlockIndex)
		{
			return ((long) fileIndex * (long) DATA_BLOCKS_PER_FILE) + (long) fileDataBlockIndex;
		}

		private static long GetAbsoluteDataByteIndex(int fileIndex, int fileDataBlockIndex)
		{
			return GetAbsoluteDataBlockIndex(fileIndex, fileDataBlockIndex) * DATA_BLOCK_SIZE;
		}

		/// <summary>
		/// Fills the shared write buffer with the data for one block.
		/// </summary>
		private byte[] FillDataBlock(int fileIndex, int fileDataBlockIndex, int blockSize)
		{
			EnsureCapacity(ref _writeBuffer, blockSize);
			FillDataBlock(_writeBuffer, blockSize, GetAbsoluteDataBlockIndex(fileIndex, fileDataBlockIndex));
			return _writeBuffer;
		}

		private static void FillDataBlock(byte[] buffer, int length, long absoluteDataBlockIndex)
		{
			var random = new Random(GetDataBlockSeed(absoluteDataBlockIndex));
			if (length == buffer.Length)
			{
				random.NextBytes(buffer);
				return;
			}

			// Random.NextBytes fills the whole array, so a partial block needs its own.
			var partialBlock = new byte[length];
			random.NextBytes(partialBlock);
			Array.Copy(partialBlock, buffer, length);
		}

		internal static byte[] GenerateDataBlock(int fileIndex, int fileDataBlockIndex, int blockSize)
		{
			var dataBlock = new byte[blockSize];
			FillDataBlock(dataBlock, blockSize, GetAbsoluteDataBlockIndex(fileIndex, fileDataBlockIndex));
			return dataBlock;
		}

		private static void EnsureCapacity(ref byte[] buffer, int length)
		{
			if (buffer.Length < length)
				buffer = new byte[length];
		}

		private static long ToBytesPerSecond(long bytes, Stopwatch stopwatch)
		{
			double seconds = stopwatch.Elapsed.TotalSeconds;
			return seconds <= 0.0001 ? 0 : (long) (bytes / seconds);
		}

		private static int GetDataBlockSeed(long absoluteDataBlockIndex)
		{
			return (int) absoluteDataBlockIndex;
		}
	}
}
