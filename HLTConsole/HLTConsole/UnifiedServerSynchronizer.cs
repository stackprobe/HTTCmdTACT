using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HLTStudio.Commons;

namespace HLTStudio
{
	public class UnifiedServerSynchronizer : IDisposable
	{
		public static UnifiedServerSynchronizer Self;

		private const string PRIMARY_CHECKPOINT_MUTEX_NAME = "HTTCmdTACT_PRIMARY_CHECKPOINT_MUTEX_NAME_{73d5c566-32ee-44bd-828d-32c7b70eccbb}";
		private const string SYNCHRONIZATION_MUTEX_NAME = "HTTCmdTACT_SYNCHRONIZATION_MUTEX_NAME_{f51b5cb6-b741-481d-97de-acdaa711468a}";
		private const string PRIMARY_CHECKPOINT_REACHED_EVENT_NAME = "HTTCmdTACT_PRIMARY_CHECKPOINT_REACHED_EVENT_NAME_{d1203149-ee87-4b9c-9212-88436c92c320}";

		private Mutex PrimaryCheckpointMutex;
		private Mutex SynchronizationMutex;
		private EventWaitHandle PrimaryCheckpointReachedEvent;
		private WindowsSessionInstanceCounter WSICounter;

		public UnifiedServerSynchronizer()
		{
			this.PrimaryCheckpointMutex = SCommon.CreateHandle_m.CreateMutex(PRIMARY_CHECKPOINT_MUTEX_NAME);
			this.SynchronizationMutex = SCommon.CreateHandle_m.CreateMutex(SYNCHRONIZATION_MUTEX_NAME);
			this.PrimaryCheckpointReachedEvent = SCommon.CreateHandle_m.CreateNamedEvent(PRIMARY_CHECKPOINT_REACHED_EVENT_NAME);

			ProcMain.WriteLog("Waiting to register this server instance.");

			this.SynchronizationMutex.WaitOne();
			this.WSICounter = new WindowsSessionInstanceCounter();
			this.SynchronizationMutex.ReleaseMutex();

			ProcMain.WriteLog("Server instance registered.");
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
		/// 待機を要求する相手のサーバーが停止している場合は同期しつつ、そのまま実行します。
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

				int wsiCount = this.WSICounter.GetCount();
				if (wsiCount == 1)
				{
					ProcMain.WriteLog("One server instance detected. Proceeding without waiting for standby.");

					break;
				}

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
				this.WSICounter.Dispose();

				this.PrimaryCheckpointMutex = null;
				this.SynchronizationMutex = null;
				this.PrimaryCheckpointReachedEvent = null;
				this.WSICounter = null;
			}
		}

		private class WindowsSessionInstanceCounter : IDisposable
		{
			private const string COUNTER_MUTEX_NAME = "HTTCmdTACT_WindowsSessionInstanceCounter_COUNTER_MUTEX_NAME_{a4ac40f9-c871-42fc-932e-822659b844f4}";
			private const string INSTANCE_SLOT_MUTEX_NAME_PREFIX = "HTTCmdTACT_WindowsSessionInstanceCounter_INSTANCE_SLOT_MUTEX_NAME_PREFIX_{7538cda8-7007-4048-88e6-7293fd4ee478}";
			private const int INSTANCE_SLOT_COUNT_MAX = 30; // rough limit

			private Mutex OwnedMutex;
			private int OwnedSlotNo;

			public WindowsSessionInstanceCounter()
			{
				Atomic(() =>
				{
					for (int slotNo = 1; slotNo <= INSTANCE_SLOT_COUNT_MAX; slotNo++)
					{
						Mutex mutex = SCommon.CreateHandle_m.CreateMutex(GetInstanceSlotMutexName(slotNo));

						if (mutex.WaitOne(0))
						{
							this.OwnedMutex = mutex;
							this.OwnedSlotNo = slotNo;
							return;
						}
						mutex.Dispose();
					}
					throw new InvalidOperationException("インスタンスが多すぎます。");
				});
			}

			public int GetCount()
			{
				int count = 0;

				Atomic(() =>
				{
					for (int slotNo = 1; slotNo <= INSTANCE_SLOT_COUNT_MAX; slotNo++)
					{
						if (slotNo == this.OwnedSlotNo)
						{
							count++;
							continue;
						}

						using (Mutex mutex = SCommon.CreateHandle_m.CreateMutex(GetInstanceSlotMutexName(slotNo)))
						{
							if (mutex.WaitOne(0))
								mutex.ReleaseMutex();
							else
								count++;
						}
					}
				});

				return count;
			}

			private static string GetInstanceSlotMutexName(int slotNo)
			{
				return $"{INSTANCE_SLOT_MUTEX_NAME_PREFIX}_{slotNo}";
			}

			public void Dispose()
			{
				Atomic(() =>
				{
					if (this.OwnedMutex != null)
					{
						this.OwnedMutex.ReleaseMutex();
						this.OwnedMutex.Dispose();
						this.OwnedMutex = null;
						this.OwnedSlotNo = 0;
					}
				});
			}

			private static void Atomic(Action routine)
			{
				using (Mutex m = SCommon.CreateHandle_m.CreateMutex(COUNTER_MUTEX_NAME))
				{
					m.WaitOne();
					try
					{
						routine();
					}
					finally
					{
						m.ReleaseMutex();
					}
				}
			}
		}
	}
}
