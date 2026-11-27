using System;
using System.IO;
using System.Text.Json;

namespace KrahmerSoft.MediaTesterLib
{
	public class Options
	{
		public bool StopProcessingOnFailure { get; set; } = true;
		public bool QuickTestAfterEachFile { get; set; } = true;
		public string TestDirectory { get; set; }
		public bool QuickFirstFailingByteMethod { get; set; } = true;
		public bool RemoveTempDataFilesUponCompletion { get; set; } = true;
		public bool SaveTestResultsFileToMedia { get; set; } = true;
		public long MaxBytesToTest { get; set; } = -1;
		public string LanguageCode { get; set; }

		public const string CONFIG_FILENAME = "MediaTesterOptions.json";

		/// <summary>
		/// Per-user location for the options file. A relative path depends on the process
		/// working directory, which is arbitrary when the app is started from a shortcut
		/// and usually read-only under Program Files.
		/// </summary>
		public static string DefaultConfigFilePath
		{
			get
			{
				string appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
				if (string.IsNullOrEmpty(appData))
					return CONFIG_FILENAME;

				return Path.Combine(appData, "MediaTester", CONFIG_FILENAME);
			}
		}

		public void Serialize(string filePath = null)
		{
			if (string.IsNullOrEmpty(filePath))
				filePath = DefaultConfigFilePath;

			string directory = Path.GetDirectoryName(filePath);
			if (!string.IsNullOrEmpty(directory))
				Directory.CreateDirectory(directory);

			File.WriteAllText(filePath, JsonSerializer.Serialize(this));
		}

		public static Options Deserialize(string filePath = null)
		{
			try
			{
				if (string.IsNullOrEmpty(filePath))
					filePath = FindConfigFile();

				if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath))
					return new Options();

				// A file containing the JSON literal null would otherwise return null.
				return JsonSerializer.Deserialize<Options>(File.ReadAllText(filePath)) ?? new Options();
			}
			catch
			{
				// If anything goes wrong just create a default object
				return new Options();
			}
		}

		private static string FindConfigFile()
		{
			string defaultPath = DefaultConfigFilePath;
			if (File.Exists(defaultPath))
				return defaultPath;

			// Older versions wrote the file to the process working directory.
			if (File.Exists(CONFIG_FILENAME))
				return CONFIG_FILENAME;

			return defaultPath;
		}
	}
}
