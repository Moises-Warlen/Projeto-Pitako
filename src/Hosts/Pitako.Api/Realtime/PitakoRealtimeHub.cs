using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;
using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Application.Services;
using Pitako.Modules.Security.Domain;
using Pitako.Modules.Tenants.Application.Abstractions;
using Pitako.Modules.Tenants.Domain;

namespace Pitako.Api.Realtime;

public sealed class PitakoRealtimeConnectionEntry(
    HubCallerContext context,
    Guid userId,
    UserScope scope,
    Guid? tenantId,
    Guid sessionId)
{
    public HubCallerContext Context { get; } = context;
    public Guid UserId { get; } = userId;
    public UserScope Scope { get; } = scope;
    public Guid? TenantId { get; } = tenantId;
    public Guid SessionId { get; } = sessionId;
}

/// <summary>
/// Registro thread-safe em memória de conexões SignalR ativas para desconexão imediata ao revogar sessão ou bloquear loja.
/// </summary>
public sealed class PitakoRealtimeConnectionRegistry(IHubContext<PitakoRealtimeHub> hubContext)
{
    private readonly ConcurrentDictionary<string, PitakoRealtimeConnectionEntry> _connections = new();

    public void Register(string connectionId, HubCallerContext context, User user, Guid sessionId)
    {
        _connections[connectionId] = new PitakoRealtimeConnectionEntry(context, user.Id, user.Scope, user.TenantId, sessionId);
    }

    public void Unregister(string connectionId) =>
        _connections.TryRemove(connectionId, out _);

    public int ActiveConnectionsCount => _connections.Count;

    public async Task<int> DisconnectTenantAsync(Guid tenantId, string reason, CancellationToken ct = default)
    {
        var targets = _connections.Values.Where(c => c.TenantId == tenantId).ToList();
        if (targets.Count == 0)
            return 0;

        try
        {
            await hubContext.Clients.Group(PitakoRealtimeHub.TenantGroup(tenantId))
                .SendAsync("sessionRevoked", new { tenantId, reason }, ct);
        }
        catch
        {
            // Prossegue com Abort mesmo se envio de notificação falhar.
        }

        foreach (var entry in targets)
        {
            _connections.TryRemove(entry.Context.ConnectionId, out _);
            entry.Context.Abort();
        }

        return targets.Count;
    }

    public async Task<int> DisconnectSessionAsync(Guid sessionId, string reason, CancellationToken ct = default)
    {
        var targets = _connections.Values.Where(c => c.SessionId == sessionId).ToList();
        if (targets.Count == 0)
            return 0;

        foreach (var entry in targets)
        {
            try
            {
                await hubContext.Clients.Client(entry.Context.ConnectionId)
                    .SendAsync("sessionRevoked", new { sessionId, reason }, ct);
            }
            catch
            {
                // Ignora erro de canal já encerrado.
            }

            _connections.TryRemove(entry.Context.ConnectionId, out _);
            entry.Context.Abort();
        }

        return targets.Count;
    }
}

/// <summary>
/// Hub SignalR em tempo real isolado por tenant (Kanban de pedidos, chamados de garçom, GPS de entregas e inbox WhatsApp).
/// </summary>
public sealed class PitakoRealtimeHub(
    AuthenticationService authService,
    IAccessTokenService accessTokenService,
    ITenantRepository tenantRepository,
    PitakoRealtimeConnectionRegistry connectionRegistry) : Hub
{
    public static string TenantGroup(Guid tenantId) => $"tenant:{tenantId:N}";
    public static string TenantModuleGroup(Guid tenantId, string moduleCode) => $"tenant:{tenantId:N}:{SystemModules.Normalize(moduleCode)}";
    public static string SaasGroup => "saas:master";

    public override async Task OnConnectedAsync()
    {
        var token = ResolveBearerToken();
        if (string.IsNullOrWhiteSpace(token))
        {
            Context.Abort();
            return;
        }

        var claims = accessTokenService.ValidateAccessToken(token);
        var userRes = await authService.ValidateActiveAccessTokenAsync(token, Context.ConnectionAborted);
        if (claims is null || userRes.IsFailure)
        {
            Context.Abort();
            return;
        }

        var user = userRes.Value;
        Context.Items["User"] = user;

        if (user.Scope == UserScope.Saas)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, SaasGroup, Context.ConnectionAborted);
        }
        else if (user.TenantId.HasValue)
        {
            var tenant = await tenantRepository.FindByIdAsync(user.TenantId.Value, Context.ConnectionAborted);
            if (tenant is null || tenant.Status is TenantStatus.Suspended or TenantStatus.Cancelled)
            {
                Context.Abort();
                return;
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, TenantGroup(user.TenantId.Value), Context.ConnectionAborted);

            if (user.HasPermission(SystemModules.Orders, PermissionAction.View) ||
                user.HasPermission(SystemModules.Pdv, PermissionAction.View))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, TenantModuleGroup(user.TenantId.Value, SystemModules.Orders), Context.ConnectionAborted);
            }
            if (user.HasPermission(SystemModules.Delivery, PermissionAction.View) ||
                user.HasPermission(SystemModules.Orders, PermissionAction.View))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, TenantModuleGroup(user.TenantId.Value, SystemModules.Delivery), Context.ConnectionAborted);
            }
            if (user.HasPermission(SystemModules.DiningHall, PermissionAction.View) ||
                user.HasPermission(SystemModules.Orders, PermissionAction.View))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, TenantModuleGroup(user.TenantId.Value, SystemModules.DiningHall), Context.ConnectionAborted);
            }
            if (user.HasPermission(SystemModules.WhatsApp, PermissionAction.View))
            {
                await Groups.AddToGroupAsync(Context.ConnectionId, TenantModuleGroup(user.TenantId.Value, SystemModules.WhatsApp), Context.ConnectionAborted);
            }
        }
        else
        {
            Context.Abort();
            return;
        }

        connectionRegistry.Register(Context.ConnectionId, Context, user, claims.SessionId);
        await base.OnConnectedAsync();
    }

    public override async Task OnDisconnectedAsync(Exception? exception)
    {
        connectionRegistry.Unregister(Context.ConnectionId);
        await base.OnDisconnectedAsync(exception);
    }

    public Task<string> PingTenantChannel()
    {
        if (Context.Items["User"] is not User user)
            throw new HubException("Sessão não autenticada.");

        return Task.FromResult(user.Scope == UserScope.Saas ? SaasGroup : TenantGroup(user.TenantId!.Value));
    }

    private string? ResolveBearerToken()
    {
        var http = Context.GetHttpContext();
        if (http is null)
            return null;

        var authHeader = http.Request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return authHeader["Bearer ".Length..].Trim();

        var qsToken = http.Request.Query["access_token"].ToString();
        return string.IsNullOrWhiteSpace(qsToken) ? null : qsToken.Trim();
    }
}
