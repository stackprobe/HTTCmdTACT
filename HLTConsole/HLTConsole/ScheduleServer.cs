using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;
using HLTStudio.Schedules;

namespace HLTStudio
{
	public static class ScheduleServer
	{
		private static long LastCheckTime = Stopwatch.GetTimestamp();
		private static SimpleDateTime CurrDateTime = SimpleDateTime.Now;

		public static void EachServerLoop()
		{
			// Check the schedule at most once per second.
			{
				long now = Stopwatch.GetTimestamp();

				if (now - LastCheckTime < Stopwatch.Frequency)
					return;

				LastCheckTime = now;
			}

			UnifiedServerSynchronizer.Self.WaitForSyncIfNeeded();

			// Catch up one second at a time and run any actions due for each second.
			{
				SimpleDateTime now = SimpleDateTime.Now;

				while (CurrDateTime < now)
				{
					CurrDateTime++;

					foreach (Action<SimpleDateTime> s_action in GetActions(CurrDateTime))
					{
						try
						{
							s_action(CurrDateTime);
						}
						catch (Exception ex)
						{
							ProcMain.WriteLog(ex);
						}
					}
				}
			}
		}

		private static IEnumerable<Action<SimpleDateTime>> GetActions(SimpleDateTime currDateTime)
		{
			if (currDateTime.ToSec() % 45L == 0)
				yield return dateTime => new Schedule_Dummy45s().Run(dateTime);

			if (currDateTime.Second == 0)
				yield return dateTime => new Schedule_Dummy1m().Run(dateTime);

			if (
				currDateTime.DayOfWeek == SimpleDateTime.DAY_OF_WEEK_火 &&
				currDateTime.Hour == 2 &&
				currDateTime.Minute == 30 &&
				currDateTime.Second == 0
				)
				yield return dateTime => new Schedule_DummyTue0230am().Run(dateTime);
		}
	}
}
