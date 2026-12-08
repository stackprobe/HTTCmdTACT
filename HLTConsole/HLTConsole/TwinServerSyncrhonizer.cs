using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio
{
	public class TwinServerSyncrhonizer : IDisposable
	{
		public static TwinServerSyncrhonizer Self;

		private const string PRIMARY_CHECKPOINT_MUTEX_NAME = "HTTCmdTACT_PRIMARY_CHECKPOINT_MUTEX_NAME_{73d5c566-32ee-44bd-828d-32c7b70eccbb}";
		private const string SYNCHRONIZATION_MUTEX_NAME = "HTTCmdTACT_SYNCHRONIZATION_MUTEX_NAME_{f51b5cb6-b741-481d-97de-acdaa711468a}";
		private const string PRIMARY_CHECKPOINT_REACHED_EVENT_NAME = "HTTCmdTACT_PRIMARY_CHECKPOINT_REACHED_EVENT_NAME_{d1203149-ee87-4b9c-9212-88436c92c320}";

		private Mutex PrimaryCheckpointMutex;
		private Mutex SynchronizationMutex;
		private EventWaitHandle PrimaryCheckpointReachedEvent;

		public TwinServerSyncrhonizer()
		{
			this.PrimaryCheckpointMutex = SCommon.CreateHandle_m.CreateMutex(PRIMARY_CHECKPOINT_MUTEX_NAME);
			this.SynchronizationMutex = SCommon.CreateHandle_m.CreateMutex(SYNCHRONIZATION_MUTEX_NAME);
			this.PrimaryCheckpointReachedEvent = SCommon.CreateHandle_m.CreateNamedEvent(PRIMARY_CHECKPOINT_REACHED_EVENT_NAME);
		}

		public void WaitForSyncIfNeeded()
		{
			this.PrimaryCheckpointMutex.WaitOne();
			this.PrimaryCheckpointReachedEvent.Set();

			if (!this.SynchronizationMutex.WaitOne(0))
			{
				ProcMain.WriteLog("Primary server entered standby mode.");

				this.SynchronizationMutex.WaitOne();

				ProcMain.WriteLog("Primary server resumed from standby mode.");
			}
			this.PrimaryCheckpointMutex.ReleaseMutex();
			this.SynchronizationMutex.ReleaseMutex();
		}

		/// <summary>
		/// ★2サーバー同期処理
		/// 副サーバーから主サーバーに待機を要求し、主サーバーが待機している間に指定された同期処理を実行します。
		/// 待機を要求する相手のサーバーは稼働している必要があります。
		/// 主サーバーから呼び出し、副サーバーを待機させた状態で同期処理を実行することもできます。
		/// </summary>
		/// <param name="routine">同期処理</param>
		public void Run(Action routine)
		{
			ProcMain.WriteLog("Secondary server initiated standby request to primary server.");

			this.SynchronizationMutex.WaitOne();

			while (this.PrimaryCheckpointMutex.WaitOne(0))
			{
				this.PrimaryCheckpointMutex.ReleaseMutex();
				this.PrimaryCheckpointReachedEvent.WaitOne(2000); // rough limit
			}

			ProcMain.WriteLog("Secondary server confirmed primary server is in standby mode.");
			ProcMain.WriteLog("Secondary server started synchronization process.");

			try
			{
				routine();
			}
			finally
			{
				this.SynchronizationMutex.ReleaseMutex();

				ProcMain.WriteLog("Secondary server completed synchronization process.");
			}
		}

		public void Dispose()
		{
			if (this.PrimaryCheckpointMutex != null)
			{
				this.PrimaryCheckpointMutex.Dispose();
				this.SynchronizationMutex.Dispose();
				this.PrimaryCheckpointReachedEvent.Dispose();

				this.PrimaryCheckpointMutex = null;
				this.SynchronizationMutex = null;
				this.PrimaryCheckpointReachedEvent = null;
			}
		}
	}
}
