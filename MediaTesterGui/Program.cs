using KrahmerSoft.MediaTesterLib;
using System;
using System.Globalization;
using System.Threading;
using System.Windows.Forms;

namespace KrahmerSoft.MediaTesterGui
{
	internal static class Program
	{
		/// <summary>
		/// The main entry point for the application.
		/// </summary>
		[STAThread]
		private static void Main()
		{
			// Deserialize never throws; it falls back to default options.
			Options mediaTesterOptions = Options.Deserialize();

			Application.EnableVisualStyles();
			Application.SetCompatibleTextRenderingDefault(false);

			bool[] restartAfterClose = new bool[] { false };
			do
			{
				ApplyLanguage(mediaTesterOptions?.LanguageCode);

				restartAfterClose[0] = false;
				Application.Run(new Main(mediaTesterOptions, restartAfterClose));
			} while (restartAfterClose[0]);
		}

		private static void ApplyLanguage(string languageCode)
		{
			if (string.IsNullOrEmpty(languageCode))
				return; // Keep the culture of the operating system (or the environment)

			if (string.Equals(Thread.CurrentThread.CurrentCulture.Name, languageCode, StringComparison.OrdinalIgnoreCase))
				return;

			try
			{
				CultureInfo culture = CultureInfo.GetCultureInfo(languageCode);
				Thread.CurrentThread.CurrentCulture = culture;
				Thread.CurrentThread.CurrentUICulture = culture;
			}
			catch (CultureNotFoundException)
			{
				LocalizedMessageBox.Show(null,
					TokenText.Format(Strings.InvalidLanguageDetails,
						"{InvalidLanguageName}", languageCode,
						"{DefaultLanguageName}", CultureInfo.CurrentCulture.Name),
					Strings.InvalidLanguage, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
			}
		}
	}
}
