using DSC.TLink.ITv2.Enumerations;
using DSC.TLink.ITv2.MediatR;
using DSC.TLink.ITv2.Messages;
using MediatR;
using Microsoft.Extensions.Options;
using NeoHub.Services.Settings;

namespace NeoHub.Services.PanelConfiguration;

public class PanelConfigurationService : IPanelConfigurationService
{
    private readonly IMediator _mediator;
    private readonly IPanelStateService _panelState;
    private readonly ILogger<PanelConfigurationService> _logger;

    private readonly string _persistPath;
    private readonly IOptionsMonitor<ApplicationSettings> _options;

    private PanelConfigurationSnapshot Snapshot(Models.SessionState session) =>
        new(PanelConfigurationSnapshot.FileName(_persistPath, session.SessionId,
            session.MaxZones, session.MaxPartitions), _logger);

    public PanelConfigurationService(
        IMediator mediator,
        IPanelStateService panelState,
        ILogger<PanelConfigurationService> logger,
        IOptionsMonitor<ApplicationSettings> options,
        ISettingsPersistenceService settings)
    {
        _mediator = mediator;
        _panelState = panelState;
        _logger = logger;
        _persistPath = settings.PersistPath;
        _options = options;
    }

    public async Task<SectionResult> ReadAllAsync(string sessionId, string installerCode, CancellationToken ct)
    {
        var session = _panelState.GetSession(sessionId);
        if (session == null)
            return new(false, "Session not found");

        await session.ConfigLock.WaitAsync(ct);
        try
        {
            return await ExecuteInConfigModeAsync(sessionId, installerCode, readWrite: false, async () =>
            {
                await ReadSectionsAsync(sessionId, CreateSendDelegate(sessionId), ct);
                return new SectionResult(true);
            }, ct);
        }
        finally
        {
            session.ConfigLock.Release();
        }
    }

    public async Task ReadSectionsAsync(string sessionId, SendSectionRead send, CancellationToken ct, bool allowCache = false)
    {
        var session = _panelState.GetSession(sessionId);
        if (session == null) return;

        var capabilities = new PanelCapabilities
        {
            MaxZones = session.MaxZones,
            MaxPartitions = session.MaxPartitions,
            MaxUsers = 0,
            MaxFOBs = 0,
            MaxProxTags = 0,
            MaxOutputs = 0,
        };
        var config = new PanelConfigurationState(capabilities);

        _logger.LogInformation("Reading panel configuration sections");

        // Enrollment must be live even when cached programming data is reused.
        // Read it first so an unrelated optional section cannot prevent discovery.
        await DeviceInventory.ReadAsync(session, send, _logger, ct);
        ct.ThrowIfCancellationRequested();
        if (_panelState.GetSession(sessionId) != session) return;

        var snapshot = Snapshot(session);
        var cache = _options.CurrentValue.CachePanelConfiguration ? snapshot : null;
        // Only initialization may reuse persisted data. Manual reads replace it.
        if (cache == null || !allowCache) snapshot.Invalidate();
        else cache.Load();
        foreach (var section in config.AllSections)
        {
            ct.ThrowIfCancellationRequested();
            if (!section.IsSupported) continue;

            try
            {
                await section.ReadAllAsync(cache?.Wrap(section,send) ?? send, ct);
                if (section == config.ZoneAttributes)
                    _logger.LogInformation("Verified [002] attributes for {Zones} zones in {Batches} batches and {Singles} individual reads",
                        config.ZoneAttributes.MaxItems, config.ZoneAttributes.BatchReads, config.ZoneAttributes.SingleReads);
                _logger.LogDebug("Read {Section}", section.DisplayName);
            }
            catch (Exception ex)
            {
                ct.ThrowIfCancellationRequested();
                _logger.LogError(ex, "Failed to read {Section}", section.DisplayName);
            }
        }

        ct.ThrowIfCancellationRequested();
        if (_panelState.GetSession(sessionId) != session) return;

        // Assignments are session-local. Revalidate them in the existing installer
        // session, even when labels and partition assignments came from the cache.
        try
        {
            await ReadVirtualMappingsAsync(session, send, ct);
        }
        catch (Exception ex)
        {
            ct.ThrowIfCancellationRequested();
            _logger.LogWarning("Virtual zone discovery interrupted ({Reason}). Use Read mappings to retry.",
                ex.GetType().Name);
        }

        ct.ThrowIfCancellationRequested();
        if (_panelState.GetSession(sessionId) != session) return;
        await PgmState.DiscoverAsync(session, send, _logger, ct);
        ct.ThrowIfCancellationRequested();
        if (_panelState.GetSession(sessionId) != session) return;
        config.LastReadAt = DateTime.UtcNow;
        config.CachedAt = cache?.ReusedAt;
        if (_options.CurrentValue.CachePanelConfiguration) cache?.Save();

        _panelState.UpdateSession(sessionId, s =>
        {
            s.Configuration = config;
            s.ApplyZones(config);
        });
        if (config.ZoneDefinitions.Verified && config.ZoneAssignments.Verified &&
            _panelState.GetSession(sessionId) == session)
            ZoneRoster.Save(_persistPath, session, _logger);
        if (session.IsInitialized && config.ZoneDefinitions.Verified)
        {
            _logger.LogInformation("Refreshed runtime zone list: {Count} configured zones", session.Zones.Count);
            _panelState.OnConfigurationComplete(sessionId);
        }
        _logger.LogInformation("Panel configuration read complete");
    }

    private async Task ReadVirtualMappingsAsync(Models.SessionState session, SendSectionRead send, CancellationToken ct)
    {
        const byte slots = 32;
        var reply = await send(new SectionRead { SectionAddress = [560, 1], Count = slots }, ct);
        ct.ThrowIfCancellationRequested();
        if (_panelState.GetSession(session.SessionId) != session) return;
        if (reply is { Module: null, Index: 0, Count: slots, SectionAddress: [560, 1] }
            && reply.SectionData.Length is 32 or 64)
        {
            int width = reply.SectionData.Length / slots;
            var mappings = new int[slots];
            for (int i = 0; i < slots; i++)
            {
                int offset = i * width;
                mappings[i] = width == 1 ? reply.SectionData[offset]
                    : (reply.SectionData[offset] << 8) | reply.SectionData[offset + 1];
            }
            if (mappings.All(zone => zone <= Math.Min(session.MaxZones, 255)))
            {
                for (int i = 0; i < slots; i++) session.VirtualZones.Assign(i + 1, mappings[i]);
                _logger.LogInformation("Read [560] virtual zone mappings in one request ({Count} assigned)",
                    mappings.Count(zone => zone != 0));
                return;
            }
        }

        // Some panels only accept one subsection per request. Stop at the
        // first unsupported slot, but never stop merely because a slot is empty.
        for (ushort slot = 1; slot <= slots; slot++)
        {
            ct.ThrowIfCancellationRequested();
            if (_panelState.GetSession(session.SessionId) != session) return;
            var single = await send(new SectionRead { SectionAddress = [560, slot] }, ct);
            if (single == null)
            {
                _logger.LogWarning("Virtual zone mapping read stopped at [560][{Slot}]", slot);
                return;
            }
            session.VirtualZones.Assign(slot, PanelControlsService.DecodeMapping(single, slot, session.MaxZones));
        }
        _logger.LogInformation("Read [560] virtual zone mappings individually ({Count} assigned)",
            session.VirtualZones.Active().Length);
    }

    private SendSectionRead CreateSendDelegate(string sessionId) =>
        async (request, token) =>
        {
            var response = await _mediator.Send(new SessionCommand
            {
                SessionID = sessionId,
                MessageData = request
            }, token);

            return response.Success ? response.MessageData as SectionReadResponse : null;
        };

    /// <summary>
    /// Enters config mode with the specified privilege, executes the operation,
    /// then always exits. Does NOT acquire the config lock.
    /// If the panel is already in programming mode, exits first to avoid "partition busy".
    /// </summary>
    public async Task<SectionResult> ExecuteInConfigModeAsync(
        string sessionId,
        string installerCode,
        bool readWrite,
        Func<Task<SectionResult>> operation,
        CancellationToken ct)
    {
        var session = _panelState.GetSession(sessionId);
        if (session == null)
            return new(false, "Session not found");

        if (readWrite) Snapshot(session).Invalidate();
        // If panel is already in programming mode, exit first to avoid "partition busy"
        if (session.IsInProgrammingMode)
        {
            _logger.LogDebug("Panel already in programming mode, exiting first");
            await ExitConfigModeAsync(sessionId, ct);
        }

        var enterResult = await EnterConfigModeAsync(sessionId, installerCode, readWrite, ct);
        if (!enterResult.Success)
            return enterResult;

        try
        {
            return await operation();
        }
        finally
        {
            using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            if (_panelState.GetSession(sessionId) == session)
                await ExitConfigModeAsync(sessionId, exitTimeout.Token);
        }
    }

    private async Task<SectionResult> EnterConfigModeAsync(
        string sessionId, string installerCode, bool readWrite, CancellationToken ct)
    {
        try
        {
            var response = await _mediator.Send(new SessionCommand
            {
                SessionID = sessionId,
                MessageData = new ConfigurationEnter
                {
                    Partition = 1,
                    ProgrammingMode = ProgrammingMode.InstallersProgramming,
                    AccessCode = installerCode,
                    ReadWrite = readWrite
                        ? ConfigurationEnter.ReadWriteAccessEnum.ReadWriteMode
                        : ConfigurationEnter.ReadWriteAccessEnum.ReadOnlyMode
                }
            }, ct);

            if (!response.Success)
            {
                _logger.LogWarning("Failed to enter config mode: {Error}", response.ErrorMessage);
                return new(false, response.ErrorMessage ?? "Failed to enter config mode");
            }

            _logger.LogDebug("Entered installer config mode ({Mode})", readWrite ? "read-write" : "read-only");
            return new(true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error entering config mode");
            return new(false, ex.Message);
        }
    }

    private async Task ExitConfigModeAsync(string sessionId, CancellationToken ct)
    {
        try
        {
            await _mediator.Send(new SessionCommand
            {
                SessionID = sessionId,
                MessageData = new ConfigurationExit()
            }, ct);

            _logger.LogDebug("Exited config mode");
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to exit config mode");
        }
    }

    public SendSectionWrite CreateWriteDelegate(string sessionId) =>
        async (request, token) =>
        {
            var response = await _mediator.Send(new SessionCommand
            {
                SessionID = sessionId,
                MessageData = request
            }, token);

            return response.Success
                ? new SectionResult(true)
                : new SectionResult(false, response.ErrorMessage ?? "Write failed");
        };
}
