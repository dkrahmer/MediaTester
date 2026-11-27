using System;
using System.Collections.Generic;

namespace KrahmerSoft.MediaTesterLib
{
	/// <summary>
	/// Exception helpers shared by the command line and GUI front-ends, which both
	/// walk the inner-exception chain when reporting a failure.
	/// </summary>
	public static class ExceptionExtensions
	{
		/// <summary>
		/// Returns the exception followed by each of its inner exceptions, outermost first.
		/// </summary>
		public static IEnumerable<Exception> Flatten(this Exception exception)
		{
			for (Exception current = exception; current != null; current = current.InnerException)
			{
				yield return current;
			}
		}
	}
}
