using Pitako.Modules.Security.Application.Abstractions;
using Pitako.Modules.Security.Domain;
using Pitako.MultiTenancy;
using Pitako.SharedKernel.Results;
using Pitako.SharedKernel.Time;

namespace Pitako.Modules.Security.Application.Services;

/// <summary>
/// Gestão de usuários e permissões com isolamento rigoroso entre níveis SaaS e Estabelecimentos (Seção 10).
/// </summary>
public sealed class UserAuthorizationService
{
    private readonly IUserRepository _userRepository;
    private readonly ISecurityAuditRepository _auditRepository;
    private readonly IPasswordHasher _passwordHasher;
    private readonly IPasswordStrengthValidator _passwordStrengthValidator;
    private readonly ITenantContext _tenantContext;
    private readonly IClock _clock;

    public UserAuthorizationService(
        IUserRepository userRepository,
        ISecurityAuditRepository auditRepository,
        IPasswordHasher passwordHasher,
        IPasswordStrengthValidator passwordStrengthValidator,
        ITenantContext tenantContext,
        IClock clock)
    {
        _userRepository = userRepository;
        _auditRepository = auditRepository;
        _passwordHasher = passwordHasher;
        _passwordStrengthValidator = passwordStrengthValidator;
        _tenantContext = tenantContext;
        _clock = clock;
    }

    public async Task<Result<User>> CreateSaasUserAsync(
        User? actor,
        string fullName,
        string email,
        string initialPassword,
        SaasRole role,
        string? ipAddress = null,
        CancellationToken cancellationToken = default,
        IEnumerable<ModulePermissionGrant>? customGrants = null)
    {
        var utcNow = _clock.UtcNow;

        if (actor is not null)
        {
            if (actor.Scope != UserScope.Saas ||
                (!actor.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer) &&
                 !actor.HasPermission(SystemModules.Security, PermissionAction.Create)))
            {
                await _auditRepository.AddAsync(new SecurityAuditLog(
                    Guid.NewGuid(), SecurityEventType.UnauthorizedMasterAccessAttempt, actor.Scope, actor.TenantId,
                    actor.Id, null, actor.NormalizedEmail, ipAddress, false,
                    "Tentativa não autorizada de criar usuário SaaS.", utcNow), cancellationToken);
                await _userRepository.SaveChangesAsync(cancellationToken);

                return Result.Failure<User>(Error.Forbidden("Security.MasterAccessDenied", "Somente administradores autorizados podem administrar usuários SaaS."));
            }

            if (actor.SaasRole != SaasRole.MasterAdministrator)
            {
                if (role == SaasRole.MasterAdministrator)
                {
                    return Result.Failure<User>(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Apenas MasterAdministrator pode criar outro MasterAdministrator."));
                }

                if (customGrants is not null && HasPrivilegeEscalationInGrants(actor, customGrants, restrictSecurityAdmin: true))
                {
                    return Result.Failure<User>(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Não é permitido conceder permissões acima do seu próprio nível de acesso."));
                }
            }
        }

        var passwordValidation = _passwordStrengthValidator.Validate(initialPassword);
        if (passwordValidation.IsFailure)
            return Result.Failure<User>(passwordValidation.Error);

        var normalizedEmail = User.NormalizeEmail(email);
        var existing = await _userRepository.FindByEmailAsync(UserScope.Saas, null, normalizedEmail, cancellationToken);
        if (existing is not null)
            return Result.Failure<User>(Error.Conflict("User.EmailAlreadyExists", "Já existe um usuário SaaS com este e-mail."));

        var userResult = User.CreateSaasUser(fullName, email, _passwordHasher.HashPassword(initialPassword), role);
        if (userResult.IsFailure)
            return userResult;

        var user = userResult.Value;
        if (customGrants is not null)
        {
            var grantsResult = user.SetCustomModulePermissions(customGrants, utcNow);
            if (grantsResult.IsFailure)
                return Result.Failure<User>(grantsResult.Error);
        }

        await _userRepository.AddAsync(user, cancellationToken);
        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.UserCreated, UserScope.Saas, null, actor?.Id, user.Id,
            user.NormalizedEmail, ipAddress, true, $"Usuário SaaS criado com perfil {role}.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);

        return Result.Success(user);
    }

    public async Task<Result<User>> CreateEstablishmentUserAsync(
        User actor,
        Guid targetTenantId,
        string fullName,
        string email,
        string initialPassword,
        EstablishmentRole role,
        string? ipAddress = null,
        CancellationToken cancellationToken = default,
        IEnumerable<ModulePermissionGrant>? customGrants = null)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        if (actor.Scope == UserScope.Establishment)
        {
            TenantGuard.EnsureOwnership(_tenantContext, targetTenantId);
            if (actor.TenantId != targetTenantId)
            {
                await RecordCrossTenantAttemptAsync(actor, targetTenantId, "Tentativa de criar usuário em outro estabelecimento.", ipAddress, utcNow, cancellationToken);
                throw new CrossTenantAccessException(actor.TenantId, targetTenantId, "Administrador de uma loja não pode criar usuários em outra loja.");
            }
        }

        if (!actor.HasPermission(SystemModules.Security, PermissionAction.Create))
            return Result.Failure<User>(Error.Forbidden("Security.CreateUserForbidden", "Permissão insuficiente para cadastrar usuários."));

        if (actor.Scope == UserScope.Establishment && !actor.HasPermission(SystemModules.Security, PermissionAction.Administer))
        {
            if (role == EstablishmentRole.Administrator)
                return Result.Failure<User>(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Apenas administradores da loja podem criar outro Administrador."));

            if (customGrants is not null && HasPrivilegeEscalationInGrants(actor, customGrants, restrictSecurityAdmin: true))
                return Result.Failure<User>(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Não é permitido conceder permissões administrativas acima do seu perfil."));
        }

        var passwordValidation = _passwordStrengthValidator.Validate(initialPassword);
        if (passwordValidation.IsFailure)
            return Result.Failure<User>(passwordValidation.Error);

        var normalizedEmail = User.NormalizeEmail(email);
        var existing = await _userRepository.FindByEmailAsync(UserScope.Establishment, targetTenantId, normalizedEmail, cancellationToken);
        if (existing is not null)
            return Result.Failure<User>(Error.Conflict("User.EmailAlreadyExists", "Já existe um usuário com este e-mail neste estabelecimento."));

        var userResult = User.CreateEstablishmentUser(targetTenantId, fullName, email, _passwordHasher.HashPassword(initialPassword), role);
        if (userResult.IsFailure)
            return userResult;

        var user = userResult.Value;
        if (customGrants is not null)
        {
            var grantsResult = user.SetCustomModulePermissions(customGrants, utcNow);
            if (grantsResult.IsFailure)
                return Result.Failure<User>(grantsResult.Error);
        }

        await _userRepository.AddAsync(user, cancellationToken);
        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.UserCreated, UserScope.Establishment, targetTenantId, actor.Id, user.Id,
            user.NormalizedEmail, ipAddress, true, $"Usuário da loja criado com perfil {role}.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);

        return Result.Success(user);
    }

    public async Task<Result> UpdateSaasUserPermissionsAsync(
        User actor,
        Guid targetUserId,
        IEnumerable<ModulePermissionGrant> grants,
        bool? isActive = null,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        if (actor.Scope != UserScope.Saas ||
            (!actor.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer) &&
             !actor.HasPermission(SystemModules.Security, PermissionAction.Edit)))
        {
            return Result.Failure(Error.Forbidden("Security.MasterAccessDenied", "Permissão insuficiente para editar usuários SaaS."));
        }

        var targetUser = await _userRepository.FindByIdAsync(targetUserId, cancellationToken);
        if (targetUser is null || targetUser.Scope != UserScope.Saas)
            return Result.Failure(Error.NotFound("User.NotFound", "Usuário SaaS alvo não encontrado."));

        if (actor.Id == targetUser.Id && actor.SaasRole != SaasRole.MasterAdministrator)
            return Result.Failure(Error.Forbidden("Security.SelfPrivilegeModificationForbidden", "Não é permitido alterar as próprias permissões."));

        if (actor.SaasRole != SaasRole.MasterAdministrator)
        {
            if (targetUser.SaasRole == SaasRole.MasterAdministrator)
                return Result.Failure(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Apenas MasterAdministrator pode editar outro MasterAdministrator."));

            if (HasPrivilegeEscalationInGrants(actor, grants, restrictSecurityAdmin: true))
                return Result.Failure(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Não é permitido conceder permissões acima do seu próprio nível de acesso."));
        }

        var result = targetUser.SetCustomModulePermissions(grants, utcNow);
        if (result.IsFailure)
            return result;

        if (isActive.HasValue)
        {
            if (!isActive.Value && targetUser.Id == actor.Id)
                return Result.Failure(Error.Validation("User.SelfDeactivateForbidden", "Você não pode desativar sua própria conta."));
            if (isActive.Value)
                targetUser.Activate(utcNow);
            else
                targetUser.Deactivate(utcNow);
        }

        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.PermissionsUpdated, UserScope.Saas, null,
            actor.Id, targetUser.Id, targetUser.NormalizedEmail, ipAddress, true,
            "Permissões de usuário SaaS atualizadas.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> SetEstablishmentUserActiveStateAsync(
        User actor,
        Guid targetUserId,
        bool isActive,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        var targetUser = await _userRepository.FindByIdAsync(targetUserId, cancellationToken);
        if (targetUser is null || targetUser.Scope != UserScope.Establishment || targetUser.TenantId is null)
            return Result.Failure(Error.NotFound("User.NotFound", "Usuário da loja não encontrado."));

        if (actor.Scope == UserScope.Establishment)
        {
            TenantGuard.EnsureOwnership(_tenantContext, targetUser.TenantId.Value);
            if (actor.TenantId != targetUser.TenantId)
            {
                await RecordCrossTenantAttemptAsync(actor, targetUser.TenantId.Value, "Tentativa de alterar status de usuário de outro estabelecimento.", ipAddress, utcNow, cancellationToken);
                throw new CrossTenantAccessException(actor.TenantId, targetUser.TenantId, "Administrador de uma loja não pode administrar usuários de outra loja.");
            }
        }

        if (!actor.HasPermission(SystemModules.Security, PermissionAction.Administer) &&
            !actor.HasPermission(SystemModules.Security, PermissionAction.Edit))
        {
            return Result.Failure(Error.Forbidden("Security.PermissionEditForbidden", "Permissão insuficiente para ativar/desativar usuários."));
        }

        if (actor.Scope == UserScope.Establishment &&
            targetUser.EstablishmentRole == EstablishmentRole.Administrator &&
            actor.EstablishmentRole != EstablishmentRole.Administrator)
        {
            return Result.Failure(Error.Forbidden("Security.AdminTargetForbidden", "Somente um Administrador principal da loja pode ativar ou desativar outro Administrador."));
        }

        if (!isActive && targetUser.Id == actor.Id)
            return Result.Failure(Error.Validation("User.SelfDeactivateForbidden", "Você não pode desativar seu próprio usuário."));

        if (isActive)
            targetUser.Activate(utcNow);
        else
            targetUser.Deactivate(utcNow);

        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.PermissionsUpdated, UserScope.Establishment, targetUser.TenantId,
            actor.Id, targetUser.Id, targetUser.NormalizedEmail, ipAddress, true,
            isActive ? "Usuário da loja reativado." : "Usuário da loja desativado.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> AdminResetUserPasswordAsync(
        User actor,
        Guid targetUserId,
        string newPassword,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        var targetUser = await _userRepository.FindByIdAsync(targetUserId, cancellationToken);
        if (targetUser is null)
            return Result.Failure(Error.NotFound("User.NotFound", "Usuário alvo não encontrado."));

        if (targetUser.Scope == UserScope.Saas)
        {
            if (actor.Scope != UserScope.Saas ||
                (!actor.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer) &&
                 !actor.HasPermission(SystemModules.Security, PermissionAction.Edit)))
            {
                return Result.Failure(Error.Forbidden("Security.MasterAccessDenied", "Permissão insuficiente para redefinir senha SaaS."));
            }

            if (targetUser.SaasRole == SaasRole.MasterAdministrator &&
                actor.SaasRole != SaasRole.MasterAdministrator)
            {
                return Result.Failure(Error.Forbidden("Security.MasterAdminTargetForbidden", "Somente um Master Administrador pode redefinir a senha de outro Master Administrador."));
            }
        }
        else if (targetUser.TenantId.HasValue)
        {
            if (actor.Scope == UserScope.Establishment)
            {
                TenantGuard.EnsureOwnership(_tenantContext, targetUser.TenantId.Value);
                if (actor.TenantId != targetUser.TenantId)
                {
                    await RecordCrossTenantAttemptAsync(actor, targetUser.TenantId.Value, "Tentativa de resetar senha de outro estabelecimento.", ipAddress, utcNow, cancellationToken);
                    throw new CrossTenantAccessException(actor.TenantId, targetUser.TenantId, "Administrador de uma loja não pode resetar senhas de outra loja.");
                }
            }

            if (!actor.HasPermission(SystemModules.Security, PermissionAction.Administer) &&
                !actor.HasPermission(SystemModules.Security, PermissionAction.Edit))
            {
                return Result.Failure(Error.Forbidden("Security.ResetPasswordForbidden", "Apenas administradores autorizados podem resetar senhas da equipe."));
            }

            if (actor.Scope == UserScope.Establishment &&
                targetUser.EstablishmentRole == EstablishmentRole.Administrator &&
                actor.EstablishmentRole != EstablishmentRole.Administrator)
            {
                return Result.Failure(Error.Forbidden("Security.AdminTargetForbidden", "Somente um Administrador principal da loja pode redefinir a senha de outro Administrador."));
            }
        }

        var strengthResult = _passwordStrengthValidator.Validate(newPassword);
        if (strengthResult.IsFailure)
            return strengthResult;

        var setRes = targetUser.AdminSetPassword(_passwordHasher.HashPassword(newPassword), utcNow);
        if (setRes.IsFailure)
            return setRes;

        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.PasswordResetCompleted, targetUser.Scope, targetUser.TenantId,
            actor.Id, targetUser.Id, targetUser.NormalizedEmail, ipAddress, true,
            "Senha redefinida diretamente pelo administrador.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> UpdateEstablishmentUserPermissionsAsync(
        User actor,
        Guid targetUserId,
        IEnumerable<ModulePermissionGrant> grants,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        var targetUser = await _userRepository.FindByIdAsync(targetUserId, cancellationToken);
        if (targetUser is null)
            return Result.Failure(Error.NotFound("User.NotFound", "Usuário alvo não encontrado."));

        if (targetUser.Scope != UserScope.Establishment || targetUser.TenantId is null)
        {
            await _auditRepository.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.UnauthorizedMasterAccessAttempt, actor.Scope, actor.TenantId,
                actor.Id, targetUser.Id, actor.NormalizedEmail, ipAddress, false,
                "Tentativa de alterar permissões de usuário SaaS via fluxo de estabelecimento.", utcNow), cancellationToken);
            await _userRepository.SaveChangesAsync(cancellationToken);

            return Result.Failure(Error.Forbidden("Security.MasterAccessDenied", "Usuário de estabelecimento não pode administrar usuários SaaS."));
        }

        if (actor.Scope == UserScope.Establishment)
        {
            TenantGuard.EnsureOwnership(_tenantContext, targetUser.TenantId.Value);
            if (actor.TenantId != targetUser.TenantId)
            {
                await RecordCrossTenantAttemptAsync(actor, targetUser.TenantId.Value, "Tentativa de alterar permissões de usuário de outro estabelecimento.", ipAddress, utcNow, cancellationToken);
                throw new CrossTenantAccessException(actor.TenantId, targetUser.TenantId, "Administrador de uma loja não pode administrar usuários de outra loja.");
            }
        }

        if (!actor.HasPermission(SystemModules.Security, PermissionAction.Administer) &&
            !actor.HasPermission(SystemModules.Security, PermissionAction.Edit))
        {
            return Result.Failure(Error.Forbidden("Security.PermissionEditForbidden", "Permissão insuficiente para editar permissões."));
        }

        if (actor.Scope == UserScope.Establishment && !actor.HasPermission(SystemModules.Security, PermissionAction.Administer))
        {
            if (actor.Id == targetUser.Id)
                return Result.Failure(Error.Forbidden("Security.SelfPrivilegeModificationForbidden", "Não é permitido alterar as próprias permissões."));

            if (targetUser.EstablishmentRole == EstablishmentRole.Administrator)
                return Result.Failure(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Apenas administradores da loja podem editar permissões de um Administrador."));

            if (HasPrivilegeEscalationInGrants(actor, grants, restrictSecurityAdmin: true))
                return Result.Failure(Error.Forbidden("Security.PrivilegeEscalationForbidden", "Não é permitido conceder permissões administrativas acima do seu perfil."));
        }

        var result = targetUser.SetCustomModulePermissions(grants, utcNow);
        if (result.IsFailure)
            return result;

        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.PermissionsUpdated, UserScope.Establishment, targetUser.TenantId,
            actor.Id, targetUser.Id, targetUser.NormalizedEmail, ipAddress, true,
            "Permissões granulares por módulo atualizadas.", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    public async Task<Result> DeleteEstablishmentUserAsync(
        User actor,
        Guid targetUserId,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(actor);
        var utcNow = _clock.UtcNow;

        var targetUser = await _userRepository.FindByIdAsync(targetUserId, cancellationToken);
        if (targetUser is null)
            return Result.Failure(Error.NotFound("User.NotFound", "Usuário alvo não encontrado."));

        if (targetUser.Scope != UserScope.Establishment || targetUser.TenantId is null)
        {
            await _auditRepository.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(), SecurityEventType.UnauthorizedMasterAccessAttempt, actor.Scope, actor.TenantId,
                actor.Id, targetUser.Id, actor.NormalizedEmail, ipAddress, false,
                "Tentativa de excluir usuário SaaS via fluxo de estabelecimento.", utcNow), cancellationToken);
            await _userRepository.SaveChangesAsync(cancellationToken);

            return Result.Failure(Error.Forbidden("Security.MasterAccessDenied", "Usuário SaaS não pode ser excluído pelo fluxo de estabelecimento."));
        }

        if (actor.Scope == UserScope.Establishment)
        {
            TenantGuard.EnsureOwnership(_tenantContext, targetUser.TenantId.Value);
            if (actor.TenantId != targetUser.TenantId)
            {
                await RecordCrossTenantAttemptAsync(actor, targetUser.TenantId.Value, "Tentativa de excluir usuário de outro estabelecimento.", ipAddress, utcNow, cancellationToken);
                throw new CrossTenantAccessException(actor.TenantId, targetUser.TenantId, "Administrador de uma loja não pode excluir usuários de outra loja.");
            }

            if (!actor.HasPermission(SystemModules.Security, PermissionAction.Delete) &&
                !actor.HasPermission(SystemModules.Security, PermissionAction.Administer))
            {
                return Result.Failure(Error.Forbidden("Security.UserDeleteForbidden", "Permissão insuficiente para excluir usuários da loja."));
            }
        }
        else if (!actor.HasPermission(SystemModules.MasterPanel, PermissionAction.Administer) &&
                 !actor.HasPermission(SystemModules.Security, PermissionAction.Delete))
        {
            return Result.Failure(Error.Forbidden("Security.MasterAccessDenied", "Permissão insuficiente para excluir usuários da loja."));
        }

        if (targetUser.Id == actor.Id)
            return Result.Failure(Error.Validation("User.SelfDeleteForbidden", "Você não pode excluir seu próprio usuário."));

        if (targetUser.EstablishmentRole == EstablishmentRole.Administrator && targetUser.IsActive)
        {
            var tenantUsers = await _userRepository.ListByTenantAsync(targetUser.TenantId.Value, cancellationToken);
            var hasAnotherActiveAdmin = tenantUsers.Any(u =>
                u.Id != targetUser.Id &&
                u.IsActive &&
                u.EstablishmentRole == EstablishmentRole.Administrator);
            if (!hasAnotherActiveAdmin)
                return Result.Failure(Error.Validation("User.LastAdminDeleteForbidden", "Não é possível excluir o único administrador ativo da loja."));
        }

        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.PermissionsUpdated, UserScope.Establishment, targetUser.TenantId,
            actor.Id, targetUser.Id, targetUser.NormalizedEmail, ipAddress, true,
            $"Usuário da loja excluído: {targetUser.FullName} ({targetUser.NormalizedEmail}).", utcNow), cancellationToken);

        _userRepository.Remove(targetUser);
        await _userRepository.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }

    /// <summary>
    /// Revoga em lote todas as sessões e invalida o SecurityStamp de usuários vinculados a um estabelecimento
    /// (ex.: suspensão por inadimplência ou remoção da loja preservando histórico e auditoria).
    /// </summary>
    public async Task<(int AffectedUsers, int RevokedSessions)> RevokeAllTenantSessionsAsync(
        Guid tenantId,
        Guid? actorUserId,
        string reason,
        bool deactivateUsers = false,
        string? ipAddress = null,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == Guid.Empty)
            return (0, 0);

        var utcNow = _clock.UtcNow;
        var users = await _userRepository.ListByTenantAsync(tenantId, cancellationToken);
        if (users.Count == 0)
            return (0, 0);

        var affectedUsers = 0;
        var revokedSessions = 0;

        foreach (var targetUser in users)
        {
            if (deactivateUsers)
            {
                var beforeActive = targetUser.Sessions.Count(s => s.RevokedAtUtc is null);
                targetUser.Deactivate(utcNow);
                revokedSessions += beforeActive;
            }
            else
            {
                revokedSessions += targetUser.RevokeAllSessions(utcNow, reason);
            }

            affectedUsers++;
            await _auditRepository.AddAsync(new SecurityAuditLog(
                Guid.NewGuid(),
                SecurityEventType.AllSessionsRevoked,
                UserScope.Establishment,
                tenantId,
                actorUserId,
                targetUser.Id,
                targetUser.NormalizedEmail,
                ipAddress,
                true,
                deactivateUsers
                    ? $"Usuário desativado e sessões revogadas preservando histórico: {reason}"
                    : $"Todas as sessões do usuário revogadas: {reason}",
                utcNow), cancellationToken);
        }

        await _userRepository.SaveChangesAsync(cancellationToken);
        return (affectedUsers, revokedSessions);
    }

    private async Task RecordCrossTenantAttemptAsync(
        User actor,
        Guid targetTenantId,
        string description,
        string? ipAddress,
        DateTimeOffset utcNow,
        CancellationToken cancellationToken)
    {
        await _auditRepository.AddAsync(new SecurityAuditLog(
            Guid.NewGuid(), SecurityEventType.CrossTenantAttemptBlocked, actor.Scope, actor.TenantId,
            actor.Id, null, actor.NormalizedEmail, ipAddress, false,
            $"{description} TargetTenant={targetTenantId}", utcNow), cancellationToken);
        await _userRepository.SaveChangesAsync(cancellationToken);
    }

    private static bool HasPrivilegeEscalationInGrants(
        User actor,
        IEnumerable<ModulePermissionGrant> grants,
        bool restrictSecurityAdmin)
    {
        foreach (var grant in grants)
        {
            if (grant.Actions == PermissionAction.None)
                continue;

            var mod = SystemModules.Normalize(grant.ModuleCode);
            if (restrictSecurityAdmin &&
                mod == SystemModules.Security &&
                (grant.Actions.HasFlag(PermissionAction.Administer) || grant.Actions.HasFlag(PermissionAction.Delete)))
            {
                return true;
            }

            if (restrictSecurityAdmin &&
                mod == SystemModules.MasterPanel &&
                grant.Actions.HasFlag(PermissionAction.Administer))
            {
                return true;
            }

            var held = actor.GetEffectivePermission(mod);
            if ((grant.Actions & ~held) != PermissionAction.None)
                return true;
        }

        return false;
    }
}
