using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio.Schedules
{
	public class Schedule_DummyTue0230am
	{
		public void Run(SimpleDateTime dateTime)
		{
			ProcMain.WriteLog("Schedule_DummyTue0230am.Run() executed. @ " + dateTime);
		}
	}
}
