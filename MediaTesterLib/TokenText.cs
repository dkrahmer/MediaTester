using System.Globalization;

namespace KrahmerSoft.MediaTesterLib
{
	/// <summary>
	/// Fills the named placeholders ("{Name}") used by the localized strings.
	/// One implementation for the whole product, so a placeholder can never be
	/// replaced in one front-end and forgotten in another.
	/// </summary>
	public static class TokenText
	{
		public static string Format(string template, string token1, string value1)
		{
			return Format(template, token1, value1, null, null, null, null);
		}

		public static string Format(string template, string token1, string value1, string token2, string value2)
		{
			return Format(template, token1, value1, token2, value2, null, null);
		}

		public static string Format(string template, string token1, string value1, string token2, string value2, string token3, string value3)
		{
			return Format(template, token1, value1, token2, value2, token3, value3, null, null);
		}

		public static string Format(string template, string token1, string value1, string token2, string value2, string token3, string value3, string token4, string value4)
		{
			if (template == null)
				return null;

			string result = template;
			result = Replace(result, token1, value1);
			result = Replace(result, token2, value2);
			result = Replace(result, token3, value3);
			result = Replace(result, token4, value4);
			return result;
		}

		/// <summary>
		/// Formats a count the way the status messages expect it (thousands separators,
		/// current culture).
		/// </summary>
		public static string Count(long value)
		{
			return value.ToString("n0", CultureInfo.CurrentCulture);
		}

		/// <summary>
		/// Formats a percentage with two decimals, as used in the progress messages.
		/// </summary>
		public static string Percent(decimal value)
		{
			return value.ToString("n2", CultureInfo.CurrentCulture);
		}

		private static string Replace(string template, string token, string value)
		{
			if (string.IsNullOrEmpty(token))
				return template;

			return template.Replace(token, value ?? string.Empty);
		}
	}
}
