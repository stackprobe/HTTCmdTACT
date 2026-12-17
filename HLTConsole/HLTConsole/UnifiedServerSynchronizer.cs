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

		private const string INSTANCE_SLOT_MUTEX_NAME_PREFIX = "HTTCmdTACT_INSTANCE_SLOT_MUTEX_NAME_PREFIX_{deb50424-ecaf-4913-9647-8f5590eb59dc}";
		private const string CHECKPOINT_MUTEX_NAME_PREFIX = "HTTCmdTACT_CHECKPOINT_MUTEX_NAME_PREFIX_{2e000be2-5d2d-437f-9c7e-62f54b43b685}";
		private const string STANDBY_MUTEX_NAME_PREFIX = "HTTCmdTACT_STANDBY_MUTEX_NAME_PREFIX_{72e780d1-9666-4d85-96c7-6f4131c6b502}";
		private const string COORDINATOR_MUTEX_NAME = "HTTCmdTACT_COORDINATOR_MUTEX_NAME_{f59b7c39-282f-4c6b-b1e6-07b0b8d08c39}";
		private const string CHECKPOINT_REACHED_EVENT_NAME = "HTTCmdTACT_CHECKPOINT_REACHED_EVENT_NAME_{562c10f6-ca96-46eb-bce8-3b077ea186cd}";
		private const int INSTANCE_SLOT_COUNT_MAX = 30; // rough limit

		private Mutex InstanceSlotMutex;
		private Mutex CheckpointMutex;
		private Mutex StandbyMutex;
		private int InstanceSlotIndex;
		private EventWaitHandle CheckpointReachedEvent;

		public UnifiedServerSynchronizer()
		{
			ProcMain.WriteLog("Waiting to register this server instance.");

			Atomic(() =>
			{
				for (int slotIndex = 0; slotIndex < INSTANCE_SLOT_COUNT_MAX; slotIndex++)
				{
					Mutex slotMutex = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(INSTANCE_SLOT_MUTEX_NAME_PREFIX, slotIndex));

					if (slotMutex.WaitOne(0))
					{
						this.InstanceSlotMutex = slotMutex;
						this.CheckpointMutex = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(CHECKPOINT_MUTEX_NAME_PREFIX, slotIndex));
						this.StandbyMutex = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(STANDBY_MUTEX_NAME_PREFIX, slotIndex));
						this.InstanceSlotIndex = slotIndex;
						this.CheckpointReachedEvent = SCommon.CreateHandle_m.CreateNamedEvent(CHECKPOINT_REACHED_EVENT_NAME);

						ProcMain.WriteLog($"Server instance registered in slot {this.InstanceSlotIndex}.");

						return;
					}
					slotMutex.Dispose();
				}
				throw new Exception($"No free server instance slots are available (limit: {INSTANCE_SLOT_COUNT_MAX}).");
			});
		}

		public void WaitForSyncIfNeeded()
		{
			this.CheckpointMutex.WaitOne();
			this.CheckpointReachedEvent.Set();

			if (!this.StandbyMutex.WaitOne(0))
			{
				ProcMain.WriteLog("This server entered standby for synchronization.");

				this.StandbyMutex.WaitOne();

				ProcMain.WriteLog("This server resumed from standby.");
			}
			this.CheckpointMutex.ReleaseMutex();
			this.StandbyMutex.ReleaseMutex();
		}

		/// <summary>
		/// ★同期処理
		/// 本サーバーから稼働中の全ての他サーバーに待機を要求し、他サーバーが待機している間に指定された同期処理を実行します。
		/// 稼働中の他サーバーが存在しない場合は同期しつつ、そのまま実行します。
		/// </summary>
		/// <param name="synchronizationAction">同期処理</param>
		public void Run(Action synchronizationAction)
		{
			ProcMain.WriteLog("This server requested synchronization with the other server instances.");

			this.CheckpointMutex.WaitOne();
			this.CheckpointReachedEvent.Set();

			Atomic(() =>
			{
				var peerCheckpointMutexes = new Mutex[INSTANCE_SLOT_COUNT_MAX];
				var peerStandbyMutexes = new Mutex[INSTANCE_SLOT_COUNT_MAX];
				var peerSlotMutexes = new Mutex[INSTANCE_SLOT_COUNT_MAX];

				for (int slotIndex = 0; slotIndex < INSTANCE_SLOT_COUNT_MAX; slotIndex++)
				{
					if (slotIndex == this.InstanceSlotIndex)
						continue;

					peerCheckpointMutexes[slotIndex] = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(CHECKPOINT_MUTEX_NAME_PREFIX, slotIndex));
					peerStandbyMutexes[slotIndex] = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(STANDBY_MUTEX_NAME_PREFIX, slotIndex));
					peerSlotMutexes[slotIndex] = SCommon.CreateHandle_m.CreateMutex(GetIndexedObjectName(INSTANCE_SLOT_MUTEX_NAME_PREFIX, slotIndex));

					peerStandbyMutexes[slotIndex].WaitOne();

					while (peerCheckpointMutexes[slotIndex].WaitOne(0))
					{
						peerCheckpointMutexes[slotIndex].ReleaseMutex();

						if (peerSlotMutexes[slotIndex].WaitOne(0))
						{
							peerSlotMutexes[slotIndex].ReleaseMutex();
							break;
						}
						this.CheckpointReachedEvent.WaitOne(2000); // rough limit
					}
				}

				ProcMain.WriteLog("All other running server instances are on standby.");
				ProcMain.WriteLog("Running the synchronization action.");

				try
				{
					synchronizationAction();
				}
				finally
				{
					ProcMain.WriteLog("The synchronization action has ended.");
					ProcMain.WriteLog("Releasing the other server instances from standby.");

					for (int slotIndex = 0; slotIndex < INSTANCE_SLOT_COUNT_MAX; slotIndex++)
					{
						if (slotIndex == this.InstanceSlotIndex)
							continue;

						peerStandbyMutexes[slotIndex].ReleaseMutex();

						peerCheckpointMutexes[slotIndex].Dispose();
						peerStandbyMutexes[slotIndex].Dispose();
						peerSlotMutexes[slotIndex].Dispose();

						peerCheckpointMutexes[slotIndex] = null;
						peerStandbyMutexes[slotIndex] = null;
						peerSlotMutexes[slotIndex] = null;
					}

					this.CheckpointMutex.ReleaseMutex();

					ProcMain.WriteLog("Standby requests released.");
				}
			});
		}

		private static string GetIndexedObjectName(string namePrefix, int index)
		{
			return $"{namePrefix}_{index}";
		}

		public void Dispose()
		{
			if (this.InstanceSlotMutex != null)
			{
				ProcMain.WriteLog($"Unregistering the server instance in slot {this.InstanceSlotIndex}.");

				this.InstanceSlotMutex.ReleaseMutex();

				this.InstanceSlotMutex.Dispose();
				this.CheckpointMutex.Dispose();
				this.StandbyMutex.Dispose();
				this.CheckpointReachedEvent.Dispose();

				this.InstanceSlotMutex = null;
				this.CheckpointMutex = null;
				this.StandbyMutex = null;
				this.CheckpointReachedEvent = null;

				ProcMain.WriteLog($"Server instance in slot {this.InstanceSlotIndex} unregistered.");
			}
		}

		private static void Atomic(Action action)
		{
			using (var coordinatorMutex = SCommon.CreateHandle_m.CreateMutex(COORDINATOR_MUTEX_NAME))
			{
				coordinatorMutex.WaitOne();
				try
				{
					action();
				}
				finally
				{
					coordinatorMutex.ReleaseMutex();
				}
			}
		}
	}
}
