using NeoHub.Services.PanelConfiguration;

namespace NeoHub.Services.Models
{
    /// <summary>
    /// Represents a complete session (panel connection) with its partitions and zones.
    /// </summary>
    public class SessionState
    {
        internal int AlarmRevision;
        internal int CheckedAlarmRevision;
        internal DateTime NextAlarmCheck;
        internal bool RefreshAlarmZones;
        internal void RequestAlarmCheck() => Interlocked.Increment(ref AlarmRevision);
        public required string SessionId { get; init; }
        internal volatile PanelActivity? LastAlarm;
        internal event Action<PanelActivity>? Activity;
        internal void PublishActivity(PanelActivity activity)
        {
            if (activity.AlarmSource != null) LastAlarm = activity;
            Activity?.Invoke(activity);
        }
        internal OpeningClosing OpenClose { get; } = new();
        internal PanelEventLog EventLog { get; } = new();
        internal VirtualZoneState VirtualZones { get; } = new();
        internal DiagnosticReports Reports { get; } = new();
        internal (int Inventory, int Health)? DeviceSchedule;
        internal DeviceHealth Health { get; } = new();
        private volatile InventorySnapshot inventory = new();
        internal event Action? InventoryChanged;
        internal InventorySnapshot Inventory
        {
            get => inventory;
            set
            {
                inventory = value;
                if (!value.Reading) InventoryChanged?.Invoke();
            }
        }
        internal PgmState Pgms { get; } = new();
        internal KeypadDisplay Keypad { get; } = new();
        public string Name => SessionId; // TODO: Allow friendly names
        public ConnectionPhase ConnectionPhase { get; set; }
        public int MaxZones { get; set; }
        public int MaxPartitions { get; set; }
        public int MaxUsers { get; set; }
        public Dictionary<byte, PartitionState> Partitions { get; } = new();
        public Dictionary<byte, ZoneState> Zones { get; private set; } = new();
        internal object ZoneGate { get; } = new();
        internal int ZoneLimit { get; set; }
        internal int[]? UnusedZones { get; private set; }

        internal void ApplyZones(PanelConfigurationState config)
        {
            if (!config.ZoneDefinitions.Verified || config.ZoneDefinitions.Values.Count != MaxZones) return;
            var defs = config.ZoneDefinitions.Values;
            var labels = config.ZoneLabels.Values;
            var assignments = config.ZoneAssignments.Values;
            lock (ZoneGate)
            {
                var next = new Dictionary<byte, ZoneState>();
                var unused = new List<int>();
                for (int z = 0; z < MaxZones; z++)
                {
                    if (defs[z] == PanelConfiguration.Sections.ZoneDefinition.NullZone)
                    {
                        unused.Add(z + 1);
                        continue;
                    }
                    if (ZoneLimit > 0 && z >= ZoneLimit) continue;
                    var number = (byte)(z + 1);
                    var zone = Zones.GetValueOrDefault(number) ?? new ZoneState { ZoneNumber = number };
                    if (z < labels.Count && !string.IsNullOrEmpty(labels[z]))
                    {
                        var label = labels[z];
                        zone.DisplayNameLine1 = label[..Math.Min(14, label.Length)].TrimEnd();
                        zone.DisplayNameLine2 = label.Length > 14 ? label[14..Math.Min(28, label.Length)].TrimEnd() : null;
                    }
                    if (config.ZoneAssignments.Verified)
                        zone.Partitions = Enumerable.Range(0, assignments.GetLength(0))
                            .Where(p => assignments[p, z]).Select(p => (byte)(p + 1)).ToList();
                    next[number] = zone;
                }
                UnusedZones = unused.ToArray();
                Zones = next;
            }
        }

        /// <summary>
        /// User slots and user-read operation state. Parallels <see cref="Configuration"/>.
        /// </summary>
        public PanelUserListState UserList { get; } = new();

        /// <summary>
        /// Installer configuration data read via SectionRead.
        /// Null until a config read is explicitly triggered by the user.
        /// </summary>
        public PanelConfigurationState? Configuration { get; set; }

        /// <summary>
        /// Whether the panel is currently in installer programming mode.
        /// Tracked via ProgrammingLeadInOut notifications from the panel.
        /// </summary>
        public bool IsInProgrammingMode { get; set; }

        /// <summary>
        /// Whether the initial configuration pull (capabilities, labels, status)
        /// has completed. User-initiated operations should wait for this.
        /// </summary>
        public bool IsInitialized { get; set; }

        /// <summary>
        /// Serializes panel configuration operations (reads and writes).
        /// Prevents the initial handler pull and user-initiated operations from interleaving.
        /// </summary>
        internal CancellationTokenSource Disconnected { get; } = new();
        public SemaphoreSlim ConfigLock { get; } = new(1, 1);

        /// <summary>
        /// When this session was established.
        /// </summary>
        public DateTime ConnectedAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// When the last message (send or receive) occurred on this session.
        /// </summary>
        public DateTime LastMessageAt { get; set; } = DateTime.UtcNow;

        /// <summary>
        /// The panel's reported date/time at the moment of the last broadcast.
        /// </summary>
        public DateTime? PanelDateTime { get; set; }

        /// <summary>
        /// The local UTC time when PanelDateTime was received, used to calculate a running clock offset.
        /// </summary>
        public DateTime? PanelDateTimeSyncedAt { get; set; }

        /// <summary>
        /// Returns the estimated current panel time by adding elapsed time since the last sync.
        /// </summary>
        public DateTime? PanelDateTimeNow =>
            PanelDateTime.HasValue && PanelDateTimeSyncedAt.HasValue
                ? PanelDateTime.Value + (DateTime.UtcNow - PanelDateTimeSyncedAt.Value)
                : null;

        public DateTime LastUpdated { get; set; } = DateTime.UtcNow;
    }
}
