using Pitako.Modules.Security.Domain;
using Pitako.Modules.Weighing.Application.Abstractions;
using Pitako.Modules.Weighing.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;
using Pitako.SharedKernel.ValueObjects;

namespace Pitako.Modules.Weighing.Application.Services;

public sealed record StoreScaleOverviewResult(
    IReadOnlyList<ScaleDeviceConfig> Devices,
    IReadOnlyList<TarePreset> TarePresets);

public sealed record ScaleProbeResult(
    ScaleDeviceConfig Device,
    bool Connected,
    string ConnectionStatus,
    decimal? WeightGrams,
    string Message);

public sealed record ScaleAutoReadResult(
    bool HasScale,
    bool Connected,
    string ConnectionStatus,
    Guid? DeviceId,
    string? DeviceName,
    string? ConnectionType,
    decimal? WeightGrams,
    decimal DefaultTareGrams,
    string Message);

/// <summary>
/// Caso de uso de configuração de balanças, taras, leitura automática (Toledo),
/// lançamento manual em contingência e auditoria de pesagens (Seção 14).
/// </summary>
public sealed class WeighingService : IWeighingOrderAttachmentService
{
    private readonly IScaleDeviceRepository _scaleRepo;
    private readonly ITarePresetRepository _tareRepo;
    private readonly IWeighingRecordRepository _recordRepo;
    private readonly IScaleTransport _scaleTransport;
    private readonly ITenantContext _tenantContext;
    private readonly IClock _clock;

    public WeighingService(
        IScaleDeviceRepository scaleRepo,
        ITarePresetRepository tareRepo,
        IWeighingRecordRepository recordRepo,
        IScaleTransport scaleTransport,
        ITenantContext tenantContext,
        IClock clock)
    {
        _scaleRepo = scaleRepo;
        _tareRepo = tareRepo;
        _recordRepo = recordRepo;
        _scaleTransport = scaleTransport;
        _tenantContext = tenantContext;
        _clock = clock;
    }

    public async Task<Result<StoreScaleOverviewResult>> GetStoreOverviewAsync(
        User actor,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<StoreScaleOverviewResult>(guard.Error);

        var devices = await _scaleRepo.ListAllAsync(cancellationToken);
        var tares = await _tareRepo.ListActiveAsync(cancellationToken);
        return Result.Success(new StoreScaleOverviewResult(devices, tares));
    }

    public async Task<Result<ScaleDeviceConfig>> UpsertScaleDeviceAsync(
        User actor,
        Guid? scaleId,
        string name,
        ScaleManufacturer manufacturer,
        ScaleConnectionType connectionType,
        string endpointOrPort,
        string protocolProfile = "TOLEDO_PRT",
        int baudRate = 9600,
        bool allowManualFallback = true,
        bool isDefault = true,
        bool isActive = true,
        CancellationToken cancellationToken = default)
    {
        var action = scaleId.HasValue && scaleId.Value != Guid.Empty ? PermissionAction.Edit : PermissionAction.Create;
        var guard = ValidateTenantActor(actor, action);
        if (guard.IsFailure)
            return Result.Failure<ScaleDeviceConfig>(guard.Error);

        var existingDevices = await _scaleRepo.ListAllAsync(cancellationToken);
        if (isDefault)
        {
            foreach (var d in existingDevices.Where(x => x.Id != scaleId && x.IsDefault))
                d.SetDefault(false);
        }

        if (scaleId.HasValue && scaleId.Value != Guid.Empty)
        {
            var target = existingDevices.FirstOrDefault(x => x.Id == scaleId.Value);
            if (target is null)
                return Result.Failure<ScaleDeviceConfig>(Error.NotFound("Scale.NotFound", "Balança não encontrada."));

            TenantGuard.EnsureOwnership(_tenantContext, target);
            var updRes = target.UpdateConfiguration(
                name,
                manufacturer,
                connectionType,
                endpointOrPort,
                protocolProfile,
                baudRate,
                allowManualFallback,
                isDefault,
                isActive);
            if (updRes.IsFailure)
                return Result.Failure<ScaleDeviceConfig>(updRes.Error);

            await _scaleRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(target);
        }

        var res = ScaleDeviceConfig.Create(
            guard.Value,
            name,
            manufacturer,
            connectionType,
            endpointOrPort,
            protocolProfile,
            baudRate,
            allowManualFallback,
            isDefault);
        if (res.IsFailure)
            return res;

        await _scaleRepo.AddAsync(res.Value, cancellationToken);
        await _scaleRepo.SaveChangesAsync(cancellationToken);
        return res;
    }

    public async Task<Result> DeleteScaleDeviceAsync(
        User actor,
        Guid scaleId,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Delete);
        if (guard.IsFailure)
            return guard;

        var scale = await _scaleRepo.FindByIdAsync(scaleId, cancellationToken);
        if (scale is null)
            return Result.Failure(Error.NotFound("Scale.NotFound", "Balança não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, scale);
        _scaleRepo.Remove(scale);
        await _scaleRepo.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> DeleteTarePresetAsync(
        User actor,
        Guid tareId,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Delete);
        if (guard.IsFailure)
            return guard;

        var tare = await _tareRepo.FindByIdAsync(tareId, cancellationToken);
        if (tare is null)
            return Result.Failure(Error.NotFound("Tare.NotFound", "Tara não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, tare);
        _tareRepo.Remove(tare);
        await _tareRepo.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result<ScaleProbeResult>> TestScaleConnectionAsync(
        User actor,
        Guid scaleId,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<ScaleProbeResult>(guard.Error);

        var scale = await _scaleRepo.FindByIdAsync(scaleId, cancellationToken);
        if (scale is null)
            return Result.Failure<ScaleProbeResult>(Error.NotFound("Scale.NotFound", "Balança não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, scale);

        if (!scale.IsActive)
        {
            scale.RecordProbeResult(false, null, "Balança desativada no cadastro da loja.", _clock.UtcNow);
            await _scaleRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(new ScaleProbeResult(scale, false, scale.ConnectionStatus.ToString(), null, scale.LastStatusMessage!));
        }

        var rawResult = await _scaleTransport.ReadRawFrameAsync(scale, cancellationToken);
        if (rawResult.IsFailure)
        {
            scale.RecordProbeResult(false, null, rawResult.Error.Message, _clock.UtcNow);
            await _scaleRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(new ScaleProbeResult(scale, false, scale.ConnectionStatus.ToString(), null, rawResult.Error.Message));
        }

        var parsedResult = ToledoScaleProtocolParser.ParseFrame(rawResult.Value);
        if (parsedResult.IsFailure)
        {
            scale.RecordProbeResult(false, null, parsedResult.Error.Message, _clock.UtcNow);
            await _scaleRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(new ScaleProbeResult(scale, false, scale.ConnectionStatus.ToString(), null, parsedResult.Error.Message));
        }

        var okMessage = $"Conectada · Peso lido: {parsedResult.Value.GrossWeightGrams:F0} g";
        scale.RecordProbeResult(true, parsedResult.Value.GrossWeightGrams, okMessage, _clock.UtcNow);
        await _scaleRepo.SaveChangesAsync(cancellationToken);

        return Result.Success(new ScaleProbeResult(
            scale,
            true,
            scale.ConnectionStatus.ToString(),
            parsedResult.Value.GrossWeightGrams,
            okMessage));
    }

    public async Task<Result<ScaleAutoReadResult>> TryAutoReadDefaultScaleAsync(
        User actor,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.View);
        if (guard.IsFailure)
            return Result.Failure<ScaleAutoReadResult>(guard.Error);

        var activeScales = await _scaleRepo.ListActiveAsync(cancellationToken);
        var tares = await _tareRepo.ListActiveAsync(cancellationToken);
        var defaultTare = tares.FirstOrDefault()?.TareWeightGrams ?? 0m;
        var scale = activeScales.FirstOrDefault();

        if (scale is null)
        {
            return Result.Success(new ScaleAutoReadResult(
                false,
                false,
                ScaleConnectionStatus.Disconnected.ToString(),
                null,
                null,
                null,
                null,
                defaultTare,
                "Nenhuma balança configurada em Integrações."));
        }

        var tracked = await _scaleRepo.FindByIdAsync(scale.Id, cancellationToken) ?? scale;
        if (tracked.ConnectionType == ScaleConnectionType.TcpIp)
        {
            var rawResult = await _scaleTransport.ReadRawFrameAsync(tracked, cancellationToken);
            if (rawResult.IsSuccess)
            {
                var parsed = ToledoScaleProtocolParser.ParseFrame(rawResult.Value);
                if (parsed.IsSuccess)
                {
                    var okMsg = $"Conectada · {parsed.Value.GrossWeightGrams:F0} g";
                    tracked.RecordProbeResult(true, parsed.Value.GrossWeightGrams, okMsg, _clock.UtcNow);
                    await _scaleRepo.SaveChangesAsync(cancellationToken);
                    return Result.Success(new ScaleAutoReadResult(
                        true,
                        true,
                        tracked.ConnectionStatus.ToString(),
                        tracked.Id,
                        tracked.Name,
                        tracked.ConnectionType.ToString(),
                        parsed.Value.GrossWeightGrams,
                        defaultTare,
                        okMsg));
                }
            }

            var errMsg = rawResult.IsFailure ? rawResult.Error.Message : "Leitura instável da balança.";
            tracked.RecordProbeResult(false, null, errMsg, _clock.UtcNow);
            await _scaleRepo.SaveChangesAsync(cancellationToken);
            return Result.Success(new ScaleAutoReadResult(
                true,
                false,
                ScaleConnectionStatus.Disconnected.ToString(),
                tracked.Id,
                tracked.Name,
                tracked.ConnectionType.ToString(),
                null,
                defaultTare,
                errMsg));
        }

        // SerialPort / UsbHid / ManualOnly: respeita o último status real conhecido (sem simular conexão).
        var isConnected = tracked.ConnectionStatus == ScaleConnectionStatus.Connected;
        return Result.Success(new ScaleAutoReadResult(
            true,
            isConnected,
            tracked.ConnectionStatus.ToString(),
            tracked.Id,
            tracked.Name,
            tracked.ConnectionType.ToString(),
            isConnected ? tracked.LastWeightGrams : null,
            defaultTare,
            tracked.LastStatusMessage ?? "Aguardando leitura automática da balança."));
    }

    public async Task<Result<ScaleDeviceConfig>> RegisterScaleDeviceAsync(
        User actor,
        string name,
        ScaleManufacturer manufacturer,
        ScaleConnectionType connectionType,
        string endpointOrPort,
        string protocolProfile = "TOLEDO_PRT",
        int baudRate = 9600,
        bool allowManualFallback = true,
        bool isDefault = false,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<ScaleDeviceConfig>(guard.Error);

        var res = ScaleDeviceConfig.Create(
            guard.Value,
            name,
            manufacturer,
            connectionType,
            endpointOrPort,
            protocolProfile,
            baudRate,
            allowManualFallback,
            isDefault);

        if (res.IsFailure)
            return res;

        await _scaleRepo.AddAsync(res.Value, cancellationToken);
        await _scaleRepo.SaveChangesAsync(cancellationToken);
        return res;
    }

    public async Task<Result<TarePreset>> RegisterTarePresetAsync(
        User actor,
        string name,
        decimal tareWeightGrams,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<TarePreset>(guard.Error);

        var res = TarePreset.Create(guard.Value, name, tareWeightGrams);
        if (res.IsFailure)
            return res;

        await _tareRepo.AddAsync(res.Value, cancellationToken);
        await _tareRepo.SaveChangesAsync(cancellationToken);
        return res;
    }

    /// <summary>
    /// Realiza pesagem automática lendo o quadro da balança configurada, aplicando tara e calculando valor por kg.
    /// </summary>
    public async Task<Result<WeighingRecord>> CaptureAutomaticWeighingAsync(
        User actor,
        Guid scaleDeviceId,
        string productName,
        decimal pricePerKilogramAmount,
        Guid? productId = null,
        Guid? tarePresetId = null,
        decimal? manualTareGrams = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<WeighingRecord>(guard.Error);

        var scale = await _scaleRepo.FindByIdAsync(scaleDeviceId, cancellationToken);
        if (scale is null)
            return Result.Failure<WeighingRecord>(Error.NotFound("Scale.NotFound", "Balança não encontrada."));

        TenantGuard.EnsureOwnership(_tenantContext, scale);
        if (!scale.IsActive)
            return Result.Failure<WeighingRecord>(Error.Conflict("Scale.Inactive", "Balança desativada."));

        var rawResult = await _scaleTransport.ReadRawFrameAsync(scale, cancellationToken);
        if (rawResult.IsFailure)
            return Result.Failure<WeighingRecord>(rawResult.Error);

        var parsedResult = ToledoScaleProtocolParser.ParseFrame(rawResult.Value);
        if (parsedResult.IsFailure)
            return Result.Failure<WeighingRecord>(parsedResult.Error);

        var tareResult = await ResolveTareGramsAsync(tarePresetId, manualTareGrams, cancellationToken);
        if (tareResult.IsFailure)
            return Result.Failure<WeighingRecord>(tareResult.Error);

        var priceRes = Money.Create(pricePerKilogramAmount);
        if (priceRes.IsFailure)
            return Result.Failure<WeighingRecord>(priceRes.Error);

        var recordRes = WeighingRecord.Create(
            guard.Value,
            actor.Id,
            productName,
            priceRes.Value,
            parsedResult.Value.GrossWeightGrams,
            tareResult.Value,
            WeighingCaptureMode.AutomaticScale,
            _clock.UtcNow,
            scale.Id,
            tarePresetId,
            productId,
            null,
            parsedResult.Value.NormalizedPayload);

        if (recordRes.IsFailure)
            return recordRes;

        await _recordRepo.AddAsync(recordRes.Value, cancellationToken);
        await _recordRepo.SaveChangesAsync(cancellationToken);
        return recordRes;
    }

    /// <summary>
    /// Contingência operacional: registra pesagem manual auditada quando a balança está indisponível.
    /// </summary>
    public async Task<Result<WeighingRecord>> RegisterManualWeighingAsync(
        User actor,
        string productName,
        decimal pricePerKilogramAmount,
        decimal grossWeightGrams,
        string manualReason,
        Guid? scaleDeviceId = null,
        Guid? productId = null,
        Guid? tarePresetId = null,
        decimal? manualTareGrams = null,
        CancellationToken cancellationToken = default)
    {
        var guard = ValidateTenantActor(actor, PermissionAction.Create);
        if (guard.IsFailure)
            return Result.Failure<WeighingRecord>(guard.Error);

        if (scaleDeviceId.HasValue && scaleDeviceId.Value != Guid.Empty)
        {
            var scale = await _scaleRepo.FindByIdAsync(scaleDeviceId.Value, cancellationToken);
            if (scale is null)
                return Result.Failure<WeighingRecord>(Error.NotFound("Scale.NotFound", "Balança não encontrada."));

            TenantGuard.EnsureOwnership(_tenantContext, scale);
            if (!scale.AllowManualFallback)
                return Result.Failure<WeighingRecord>(Error.Forbidden("Weighing.ManualDisabled", "Esta balança exige leitura automática e bloqueia lançamento manual."));
        }

        var tareResult = await ResolveTareGramsAsync(tarePresetId, manualTareGrams, cancellationToken);
        if (tareResult.IsFailure)
            return Result.Failure<WeighingRecord>(tareResult.Error);

        var priceRes = Money.Create(pricePerKilogramAmount);
        if (priceRes.IsFailure)
            return Result.Failure<WeighingRecord>(priceRes.Error);

        var recordRes = WeighingRecord.Create(
            guard.Value,
            actor.Id,
            productName,
            priceRes.Value,
            grossWeightGrams,
            tareResult.Value,
            WeighingCaptureMode.ManualFallback,
            _clock.UtcNow,
            scaleDeviceId,
            tarePresetId,
            productId,
            manualReason,
            null);

        if (recordRes.IsFailure)
            return recordRes;

        await _recordRepo.AddAsync(recordRes.Value, cancellationToken);
        await _recordRepo.SaveChangesAsync(cancellationToken);
        return recordRes;
    }

    public async Task<Result<WeighingRecord>> GetValidatedRecordAsync(
        Guid weighingRecordId,
        CancellationToken cancellationToken = default)
    {
        TenantGuard.EnsureResolved(_tenantContext);

        var record = await _recordRepo.FindByIdAsync(weighingRecordId, cancellationToken);
        if (record is null)
            return Result.Failure<WeighingRecord>(Error.NotFound("Weighing.NotFound", "Registro de pesagem não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, record);
        return Result.Success(record);
    }

    public async Task<Result<WeighingRecord>> AttachToOrderAsync(
        User actor,
        Guid weighingRecordId,
        Guid orderId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var currentTenantId = TenantGuard.EnsureResolved(_tenantContext);
        if (actor.Scope == UserScope.Establishment && actor.TenantId != currentTenantId)
            throw new CrossTenantAccessException(actor.TenantId, currentTenantId, "Tentativa de vincular pesagem de outro estabelecimento.");

        var allowed = actor.HasPermission(SystemModules.Weighing, PermissionAction.Edit) ||
                      actor.HasPermission(SystemModules.Orders, PermissionAction.Create) ||
                      actor.HasPermission(SystemModules.Orders, PermissionAction.Edit);
        if (!allowed)
            return Result.Failure<WeighingRecord>(Error.Forbidden("Weighing.Forbidden", "Permissão insuficiente para vincular pesagem ao pedido."));

        var record = await _recordRepo.FindByIdAsync(weighingRecordId, cancellationToken);
        if (record is null)
            return Result.Failure<WeighingRecord>(Error.NotFound("Weighing.NotFound", "Registro de pesagem não encontrado."));

        TenantGuard.EnsureOwnership(_tenantContext, record);

        var attachRes = record.AttachToOrder(orderId);
        if (attachRes.IsFailure)
            return Result.Failure<WeighingRecord>(attachRes.Error);

        await _recordRepo.SaveChangesAsync(cancellationToken);
        return Result.Success(record);
    }

    private async Task<Result<decimal>> ResolveTareGramsAsync(
        Guid? tarePresetId,
        decimal? manualTareGrams,
        CancellationToken cancellationToken)
    {
        if (tarePresetId.HasValue && tarePresetId.Value != Guid.Empty)
        {
            var preset = await _tareRepo.FindByIdAsync(tarePresetId.Value, cancellationToken);
            if (preset is null)
                return Result.Failure<decimal>(Error.NotFound("Tare.NotFound", "Tara pré-cadastrada não encontrada."));

            TenantGuard.EnsureOwnership(_tenantContext, preset);
            if (!preset.IsActive)
                return Result.Failure<decimal>(Error.Conflict("Tare.Inactive", "Tara desativada."));

            return Result.Success(preset.TareWeightGrams);
        }

        return Result.Success(manualTareGrams ?? 0m);
    }

    private Result<Guid> ValidateTenantActor(User actor, PermissionAction action)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var currentTenantId = TenantGuard.EnsureResolved(_tenantContext);

        if (actor.Scope == UserScope.Establishment && actor.TenantId != currentTenantId)
            throw new CrossTenantAccessException(actor.TenantId, currentTenantId, "Tentativa de operar balança/pesagem de outro estabelecimento.");

        if (!actor.HasPermission(SystemModules.Weighing, action))
            return Result.Failure<Guid>(Error.Forbidden("Weighing.Forbidden", "Permissão insuficiente para operar pesagem e balança."));

        return Result.Success(currentTenantId);
    }
}
