"use client";

import { Check, Plus, ShieldCheck, Users, X } from "lucide-react";
import { useCallback, useEffect, useState } from "react";
import { apiFetch } from "@/lib/api";
import {
  getSaasRoleDefaultModules,
  getStoreRoleDefaultModules,
  ManagedUserDto,
  SAAS_PERMISSION_MODULES,
  SAAS_ROLES,
  STORE_PERMISSION_MODULES,
  STORE_ROLES
} from "@/lib/permissionsCatalog";

export function MasterSaasUsersTab({
  accessToken,
  onNotify
}: {
  accessToken: string;
  onNotify: (message: string, kind?: "success" | "error") => void;
}) {
  const [users, setUsers] = useState<ManagedUserDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);

  const [fullName, setFullName] = useState("");
  const [email, setEmail] = useState("");
  const [password, setPassword] = useState("Pitako@2026");
  const [role, setRole] = useState("4");
  const [selectedModules, setSelectedModules] = useState<string[]>(getSaasRoleDefaultModules(4));

  const [editingUser, setEditingUser] = useState<ManagedUserDto | null>(null);
  const [editModules, setEditModules] = useState<string[]>([]);
  const [editIsActive, setEditIsActive] = useState(true);

  const [resetUser, setResetUser] = useState<ManagedUserDto | null>(null);
  const [resetPassword, setResetPassword] = useState("Pitako@2026");

  const loadSaasUsers = useCallback(async () => {
    if (!accessToken) return;
    setLoading(true);
    const res = await apiFetch<ManagedUserDto[]>("/api/v1/master/saas-users", {}, accessToken);
    setLoading(false);
    if (res.ok && Array.isArray(res.data)) {
      setUsers(res.data);
    }
  }, [accessToken]);

  useEffect(() => {
    void loadSaasUsers();
  }, [loadSaasUsers]);

  function handleRoleChange(nextRole: string) {
    setRole(nextRole);
    setSelectedModules(getSaasRoleDefaultModules(Number(nextRole)));
  }

  function toggleCreateModule(code: string) {
    setSelectedModules((prev) => (prev.includes(code) ? prev.filter((c) => c !== code) : [...prev, code]));
  }

  function toggleEditModule(code: string) {
    setEditModules((prev) => (prev.includes(code) ? prev.filter((c) => c !== code) : [...prev, code]));
  }

  async function handleCreateSaasUser(e: React.FormEvent) {
    e.preventDefault();
    if (selectedModules.length === 0) {
      onNotify("Selecione pelo menos uma permissão de módulo para o usuário SaaS.", "error");
      return;
    }
    setBusy(true);
    const res = await apiFetch<ManagedUserDto>(
      "/api/v1/master/saas-users",
      {
        method: "POST",
        body: JSON.stringify({
          fullName: fullName.trim(),
          email: email.trim(),
          password,
          role: Number(role),
          allowedModules: selectedModules
        })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      setFullName("");
      setEmail("");
      await loadSaasUsers();
      onNotify("Usuário SaaS criado com permissões definidas!");
    } else {
      onNotify(res.errorMessage || "Erro ao criar usuário SaaS.", "error");
    }
  }

  async function handleSaveEdit(e: React.FormEvent) {
    e.preventDefault();
    if (!editingUser) return;
    setBusy(true);
    const res = await apiFetch<ManagedUserDto>(
      `/api/v1/master/saas-users/${editingUser.id}/permissions`,
      {
        method: "PUT",
        body: JSON.stringify({
          allowedModules: editModules,
          isActive: editIsActive
        })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      setEditingUser(null);
      await loadSaasUsers();
      onNotify(`Permissões SaaS de ${editingUser.fullName} atualizadas!`);
    } else {
      onNotify(res.errorMessage || "Erro ao atualizar usuário SaaS.", "error");
    }
  }

  async function handleResetSaasPassword(e: React.FormEvent) {
    e.preventDefault();
    if (!resetUser) return;
    setBusy(true);
    const res = await apiFetch(
      `/api/v1/master/saas-users/${resetUser.id}/reset-password`,
      {
        method: "POST",
        body: JSON.stringify({ newPassword: resetPassword.trim() })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      onNotify(`Senha redefinida para ${resetUser.fullName}!`);
      setResetUser(null);
      setResetPassword("Pitako@2026");
    } else {
      onNotify(res.errorMessage || "Erro ao redefinir senha do usuário SaaS.", "error");
    }
  }

  return (
    <div className="grid gap-8 lg:grid-cols-3">
      <section className="space-y-4 rounded-xl border border-zinc-800 bg-zinc-900 p-5 lg:col-span-2">
        <div className="flex flex-wrap items-center justify-between gap-2">
          <div>
            <h2 className="flex items-center gap-2 text-lg font-semibold text-white">
              <Users className="h-5 w-5 text-red-400" /> Equipe da Operadora SaaS ({users.length})
            </h2>
            <p className="text-xs text-zinc-400">
              Controle exatamente quais áreas do Painel Master cada usuário do SaaS pode acessar.
            </p>
          </div>
          {loading && <span className="text-xs text-zinc-400">Carregando...</span>}
        </div>

        <div className="space-y-3">
          {users.map((u) => (
            <div key={u.id} className="rounded-xl border border-zinc-800 bg-zinc-950 p-4">
              <div className="flex flex-wrap items-center justify-between gap-2">
                <div>
                  <p className="text-sm font-bold text-white">{u.fullName}</p>
                  <p className="text-xs text-zinc-400">{u.normalizedEmail}</p>
                </div>
                <div className="flex flex-wrap items-center gap-2">
                  <span className="rounded-full bg-red-600/20 px-2.5 py-0.5 text-[11px] font-bold text-red-300">
                    {u.role}
                  </span>
                  <span
                    className={`rounded-full px-2.5 py-0.5 text-[11px] font-bold ${
                      u.isActive ? "bg-emerald-500/20 text-emerald-300" : "bg-rose-500/20 text-rose-300"
                    }`}
                  >
                    {u.isActive ? "Ativo" : "Inativo"}
                  </span>
                  <button
                    type="button"
                    onClick={() => {
                      setResetUser(null);
                      setEditingUser(u);
                      setEditModules(u.allowedModules || []);
                      setEditIsActive(u.isActive);
                    }}
                    className="rounded-lg border border-zinc-700 px-3 py-1 text-xs font-semibold text-white hover:bg-zinc-800"
                  >
                    Editar Permissões
                  </button>
                  <button
                    type="button"
                    onClick={() => {
                      setEditingUser(null);
                      setResetUser(u);
                      setResetPassword("Pitako@2026");
                    }}
                    className="rounded-lg border border-amber-600/40 bg-amber-500/10 px-3 py-1 text-xs font-semibold text-amber-300 hover:bg-amber-500/20"
                  >
                    Resetar Senha
                  </button>
                </div>
              </div>
              <div className="mt-2.5 flex flex-wrap gap-1.5">
                {(u.allowedModules || []).map((mod) => {
                  const meta = SAAS_PERMISSION_MODULES.find((m) => m.code === mod);
                  return (
                    <span
                      key={mod}
                      className="rounded-md border border-zinc-800 bg-zinc-900 px-2 py-0.5 text-[10px] font-medium text-zinc-300"
                    >
                      {meta?.label || mod}
                    </span>
                  );
                })}
              </div>
            </div>
          ))}
        </div>

        {editingUser && (
          <form onSubmit={handleSaveEdit} className="space-y-3 rounded-xl border border-red-500/40 bg-zinc-950 p-4 text-xs">
            <div className="flex items-center justify-between">
              <h3 className="flex items-center gap-1.5 text-sm font-bold text-white">
                <ShieldCheck className="h-4 w-4 text-emerald-400" /> Permissões de {editingUser.fullName}
              </h3>
              <button type="button" onClick={() => setEditingUser(null)} className="text-zinc-400 underline">
                Cancelar
              </button>
            </div>
            <label className="inline-flex items-center gap-2 font-semibold text-zinc-200">
              <input type="checkbox" checked={editIsActive} onChange={(e) => setEditIsActive(e.target.checked)} />
              Conta ativa para login no Painel Master SaaS
            </label>
            <div className="grid gap-2 sm:grid-cols-2">
              {SAAS_PERMISSION_MODULES.map((m) => (
                <label key={m.code} className="flex items-start gap-2 rounded-lg border border-zinc-800 bg-zinc-900 p-2.5">
                  <input
                    type="checkbox"
                    checked={editModules.includes(m.code)}
                    onChange={() => toggleEditModule(m.code)}
                    className="mt-0.5"
                  />
                  <span>
                    <strong className="block text-zinc-100">{m.label}</strong>
                    <span className="text-[10px] text-zinc-400">{m.description}</span>
                  </span>
                </label>
              ))}
            </div>
            <button
              type="submit"
              disabled={busy}
              className="inline-flex items-center gap-1.5 rounded-lg bg-emerald-600 px-4 py-2 font-semibold text-white hover:bg-emerald-700 disabled:opacity-50"
            >
              <Check className="h-4 w-4" /> {busy ? "Salvando..." : "Salvar Permissões SaaS"}
            </button>
          </form>
        )}

        {resetUser && (
          <form onSubmit={handleResetSaasPassword} className="space-y-3 rounded-xl border border-amber-500/40 bg-zinc-950 p-4 text-xs">
            <div className="flex items-center justify-between">
              <strong className="text-sm text-amber-300">Resetar Senha SaaS: {resetUser.fullName}</strong>
              <button type="button" onClick={() => setResetUser(null)} className="text-zinc-400 hover:text-white">
                <X className="h-4 w-4" />
              </button>
            </div>
            <p className="text-zinc-400">Defina uma nova senha temporária e avise o colaborador ({resetUser.normalizedEmail}).</p>
            <div className="flex flex-wrap items-center gap-2">
              <input
                type="text"
                value={resetPassword}
                onChange={(e) => setResetPassword(e.target.value)}
                minLength={6}
                required
                placeholder="Nova senha (mín. 6 caracteres)"
                className="flex-1 rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white"
              />
              <button
                type="submit"
                disabled={busy}
                className="inline-flex items-center gap-1.5 rounded-lg bg-amber-600 px-4 py-2 font-semibold text-white hover:bg-amber-700 disabled:opacity-50"
              >
                <Check className="h-4 w-4" /> {busy ? "Aplicando..." : "Confirmar Nova Senha"}
              </button>
            </div>
          </form>
        )}
      </section>

      <section className="rounded-xl border border-zinc-800 bg-zinc-900 p-5">
        <h2 className="mb-3 flex items-center gap-1.5 text-lg font-semibold text-white">
          <Plus className="h-4 w-4 text-red-400" /> Novo Usuário SaaS
        </h2>
        <form onSubmit={handleCreateSaasUser} className="space-y-3 text-xs">
          <input
            value={fullName}
            onChange={(e) => setFullName(e.target.value)}
            required
            placeholder="Nome completo do colaborador"
            className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white"
          />
          <input
            type="email"
            value={email}
            onChange={(e) => setEmail(e.target.value)}
            required
            placeholder="E-mail de acesso SaaS"
            className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white"
          />
          <input
            type="text"
            value={password}
            onChange={(e) => setPassword(e.target.value)}
            required
            placeholder="Senha forte inicial"
            className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white"
          />
          <div>
            <label className="mb-1 block text-zinc-400">Perfil Base</label>
            <select
              value={role}
              onChange={(e) => handleRoleChange(e.target.value)}
              className="w-full rounded-lg border border-zinc-700 bg-zinc-950 px-3 py-2 text-sm text-white"
            >
              {SAAS_ROLES.map((r) => (
                <option key={r.code} value={String(r.code)}>
                  {r.label}
                </option>
              ))}
            </select>
          </div>
          <div className="space-y-2 rounded-lg border border-zinc-800 bg-zinc-950 p-3">
            <div className="flex items-center justify-between">
              <span className="font-bold text-zinc-200">Permissões Escolhidas ({selectedModules.length})</span>
              <button
                type="button"
                onClick={() => setSelectedModules(SAAS_PERMISSION_MODULES.map((m) => m.code))}
                className="text-[11px] font-semibold text-red-400 underline"
              >
                Marcar tudo
              </button>
            </div>
            <div className="max-h-56 space-y-1.5 overflow-y-auto pr-1">
              {SAAS_PERMISSION_MODULES.map((m) => (
                <label key={m.code} className="flex items-start gap-2 rounded-md border border-zinc-800 bg-zinc-900 p-2">
                  <input
                    type="checkbox"
                    checked={selectedModules.includes(m.code)}
                    onChange={() => toggleCreateModule(m.code)}
                    className="mt-0.5"
                  />
                  <span>
                    <strong className="block text-zinc-100">{m.label}</strong>
                    <span className="block text-[10px] text-zinc-400">{m.description}</span>
                  </span>
                </label>
              ))}
            </div>
          </div>
          <button
            type="submit"
            disabled={busy}
            className="w-full rounded-lg bg-red-600 py-2.5 text-sm font-semibold text-white hover:bg-red-700 disabled:opacity-50"
          >
            {busy ? "Criando..." : "Criar Usuário SaaS"}
          </button>
        </form>
      </section>
    </div>
  );
}

export function MasterStoreUsersModal({
  store,
  accessToken,
  onClose,
  onNotify
}: {
  store: { id: string; tradeName: string; slug: string } | null;
  accessToken: string;
  onClose: () => void;
  onNotify: (message: string, kind?: "success" | "error") => void;
}) {
  const [users, setUsers] = useState<ManagedUserDto[]>([]);
  const [loading, setLoading] = useState(false);
  const [busy, setBusy] = useState(false);

  const [newName, setNewName] = useState("");
  const [newEmail, setNewEmail] = useState("");
  const [newPassword, setNewPassword] = useState("Loja@12345");
  const [newRole, setNewRole] = useState("1");
  const [newModules, setNewModules] = useState<string[]>(getStoreRoleDefaultModules(1));

  const [editingUser, setEditingUser] = useState<ManagedUserDto | null>(null);
  const [editModules, setEditModules] = useState<string[]>([]);
  const [editActive, setEditActive] = useState(true);

  const [resetUser, setResetUser] = useState<ManagedUserDto | null>(null);
  const [resetPassword, setResetPassword] = useState("Loja@12345");

  const loadStoreUsers = useCallback(async () => {
    if (!store || !accessToken) return;
    setLoading(true);
    const res = await apiFetch<ManagedUserDto[]>(`/api/v1/master/establishments/${store.id}/users`, {}, accessToken);
    setLoading(false);
    if (res.ok && Array.isArray(res.data)) {
      setUsers(res.data);
    }
  }, [store, accessToken]);

  useEffect(() => {
    void loadStoreUsers();
  }, [loadStoreUsers]);

  if (!store) return null;

  function handleRoleSelect(nextRole: string) {
    setNewRole(nextRole);
    setNewModules(getStoreRoleDefaultModules(Number(nextRole)));
  }

  function toggleNewModule(code: string) {
    setNewModules((prev) => (prev.includes(code) ? prev.filter((c) => c !== code) : [...prev, code]));
  }

  function toggleEditModule(code: string) {
    setEditModules((prev) => (prev.includes(code) ? prev.filter((c) => c !== code) : [...prev, code]));
  }

  async function handleCreateUser(e: React.FormEvent) {
    e.preventDefault();
    if (!store) return;
    if (newModules.length === 0) {
      onNotify("Selecione pelo menos um módulo de permissão para este usuário da loja.", "error");
      return;
    }
    setBusy(true);
    const res = await apiFetch<ManagedUserDto>(
      `/api/v1/master/establishments/${store.id}/users`,
      {
        method: "POST",
        body: JSON.stringify({
          fullName: newName.trim(),
          email: newEmail.trim(),
          password: newPassword,
          role: Number(newRole),
          allowedModules: newModules
        })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      setNewName("");
      setNewEmail("");
      await loadStoreUsers();
      onNotify(`Usuário criado na loja '${store.tradeName}'! Dados enviados por e-mail.`);
    } else {
      onNotify(res.errorMessage || "Erro ao criar usuário na loja.", "error");
    }
  }

  async function handleSaveEdit(e: React.FormEvent) {
    e.preventDefault();
    if (!store || !editingUser) return;
    setBusy(true);
    const res = await apiFetch<ManagedUserDto>(
      `/api/v1/master/establishments/${store.id}/users/${editingUser.id}/permissions`,
      {
        method: "PUT",
        body: JSON.stringify({
          allowedModules: editModules,
          isActive: editActive
        })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      setEditingUser(null);
      await loadStoreUsers();
      onNotify(`Permissões de ${editingUser.fullName} atualizadas!`);
    } else {
      onNotify(res.errorMessage || "Erro ao atualizar permissões do usuário.", "error");
    }
  }

  async function handleResetStorePassword(e: React.FormEvent) {
    e.preventDefault();
    if (!store || !resetUser) return;
    setBusy(true);
    const res = await apiFetch(
      `/api/v1/master/establishments/${store.id}/users/${resetUser.id}/reset-password`,
      {
        method: "POST",
        body: JSON.stringify({ newPassword: resetPassword.trim() })
      },
      accessToken
    );
    setBusy(false);
    if (res.ok) {
      onNotify(`Senha redefinida para ${resetUser.fullName} (${resetUser.normalizedEmail})!`);
      setResetUser(null);
      setResetPassword("Loja@12345");
    } else {
      onNotify(res.errorMessage || "Erro ao redefinir senha do usuário da loja.", "error");
    }
  }

  return (
    <div className="fixed inset-0 z-50 flex items-center justify-center bg-black/75 p-4 backdrop-blur-sm">
      <div className="max-h-[90vh] w-full max-w-5xl overflow-y-auto rounded-2xl border border-zinc-800 bg-zinc-900 p-5 text-zinc-100 shadow-2xl">
        <div className="mb-4 flex items-center justify-between border-b border-zinc-800 pb-3">
          <div>
            <h2 className="text-lg font-bold text-white">
              Usuários & Permissões · {store.tradeName}
            </h2>
            <p className="text-xs text-zinc-400">
              Crie usuários Administradores ou operacionais escolhendo as permissões exatas · Portal: <code>/portal/{store.slug}</code>
            </p>
          </div>
          <button type="button" onClick={onClose} className="rounded-lg bg-zinc-800 p-2 text-zinc-300 hover:text-white" aria-label="Fechar">
            <X className="h-4 w-4" />
          </button>
        </div>

        <div className="grid gap-6 lg:grid-cols-5">
          <div className="space-y-3 lg:col-span-3">
            <div className="flex items-center justify-between">
              <h3 className="text-sm font-bold text-white">Usuários Cadastrados ({users.length})</h3>
              {loading && <span className="text-xs text-zinc-400">Carregando...</span>}
            </div>

            {users.length === 0 ? (
              <div className="rounded-xl border border-dashed border-zinc-700 p-5 text-center text-xs text-zinc-400">
                Nenhum usuário encontrado para esta loja. Crie o primeiro Administrador ou operador ao lado.
              </div>
            ) : (
              <div className="space-y-2.5">
                {users.map((u) => (
                  <div key={u.id} className="rounded-xl border border-zinc-800 bg-zinc-950 p-3.5 text-xs">
                    <div className="flex flex-wrap items-center justify-between gap-2">
                      <div>
                        <p className="font-bold text-white">{u.fullName}</p>
                        <p className="text-zinc-400">{u.normalizedEmail}</p>
                      </div>
                      <div className="flex items-center gap-1.5">
                        <span className="rounded-full bg-zinc-800 px-2.5 py-0.5 text-[10px] font-bold text-zinc-200">{u.role}</span>
                        <span className={`rounded-full px-2 py-0.5 text-[10px] font-bold ${u.isActive ? "bg-emerald-500/20 text-emerald-300" : "bg-rose-500/20 text-rose-300"}`}>
                          {u.isActive ? "Ativo" : "Inativo"}
                        </span>
                        <button
                          type="button"
                          onClick={() => {
                            setResetUser(null);
                            setEditingUser(u);
                            setEditModules(u.allowedModules || []);
                            setEditActive(u.isActive);
                          }}
                          className="rounded-lg border border-zinc-700 px-2.5 py-1 text-[11px] font-semibold text-white hover:bg-zinc-800"
                        >
                          Permissões
                        </button>
                        <button
                          type="button"
                          onClick={() => {
                            setEditingUser(null);
                            setResetUser(u);
                            setResetPassword("Loja@12345");
                          }}
                          className="rounded-lg border border-amber-600/40 bg-amber-500/10 px-2.5 py-1 text-[11px] font-semibold text-amber-300 hover:bg-amber-500/20"
                        >
                          Resetar Senha
                        </button>
                      </div>
                    </div>
                    <div className="mt-2 flex flex-wrap gap-1">
                      {(u.allowedModules || []).slice(0, 7).map((m) => (
                        <span key={m} className="rounded bg-zinc-900 px-1.5 py-0.5 text-[10px] text-zinc-400">
                          {STORE_PERMISSION_MODULES.find((opt) => opt.code === m)?.label || m}
                        </span>
                      ))}
                      {(u.allowedModules?.length ?? 0) > 7 && (
                        <span className="rounded bg-zinc-800 px-1.5 py-0.5 text-[10px] text-zinc-300">
                          +{(u.allowedModules?.length ?? 0) - 7}
                        </span>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            )}

            {editingUser && (
              <form onSubmit={handleSaveEdit} className="space-y-3 rounded-xl border border-red-500/40 bg-zinc-950 p-4 text-xs">
                <div className="flex items-center justify-between">
                  <strong className="text-white">Editar Permissões · {editingUser.fullName}</strong>
                  <button type="button" onClick={() => setEditingUser(null)} className="text-zinc-400 underline">Fechar</button>
                </div>
                <label className="inline-flex items-center gap-2 text-zinc-200">
                  <input type="checkbox" checked={editActive} onChange={(e) => setEditActive(e.target.checked)} />
                  Usuário ativo
                </label>
                <div className="grid max-h-56 gap-1.5 overflow-y-auto sm:grid-cols-2">
                  {STORE_PERMISSION_MODULES.map((m) => (
                    <label key={m.code} className="flex items-start gap-2 rounded-lg border border-zinc-800 bg-zinc-900 p-2">
                      <input type="checkbox" checked={editModules.includes(m.code)} onChange={() => toggleEditModule(m.code)} className="mt-0.5" />
                      <span>
                        <strong className="block text-zinc-100">{m.label}</strong>
                        <span className="text-[10px] text-zinc-400">{m.description}</span>
                      </span>
                    </label>
                  ))}
                </div>
                <button type="submit" disabled={busy} className="rounded-lg bg-emerald-600 px-4 py-2 font-bold text-white hover:bg-emerald-700 disabled:opacity-50">
                  {busy ? "Salvando..." : "Salvar Alterações"}
                </button>
              </form>
            )}

            {resetUser && (
              <form onSubmit={handleResetStorePassword} className="space-y-3 rounded-xl border border-amber-500/40 bg-zinc-950 p-4 text-xs">
                <div className="flex items-center justify-between">
                  <strong className="text-amber-300">Resetar Senha: {resetUser.fullName}</strong>
                  <button type="button" onClick={() => setResetUser(null)} className="text-zinc-400 hover:text-white">
                    <X className="h-4 w-4" />
                  </button>
                </div>
                <p className="text-zinc-400">
                  Caso o funcionário tenha esquecido o acesso ({resetUser.normalizedEmail}), defina uma nova senha:
                </p>
                <div className="flex flex-wrap items-center gap-2">
                  <input
                    type="text"
                    value={resetPassword}
                    onChange={(e) => setResetPassword(e.target.value)}
                    minLength={6}
                    required
                    placeholder="Nova senha temporária"
                    className="flex-1 rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white"
                  />
                  <button
                    type="submit"
                    disabled={busy}
                    className="rounded-lg bg-amber-600 px-4 py-2 font-bold text-white hover:bg-amber-700 disabled:opacity-50"
                  >
                    {busy ? "Aplicando..." : "Confirmar Nova Senha"}
                  </button>
                </div>
              </form>
            )}
          </div>

          <form onSubmit={handleCreateUser} className="space-y-3 rounded-xl border border-zinc-800 bg-zinc-950 p-4 text-xs lg:col-span-2">
            <h3 className="text-sm font-bold text-white">+ Novo Usuário nesta Loja</h3>
            <input value={newName} onChange={(e) => setNewName(e.target.value)} required placeholder="Nome completo" className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white" />
            <input type="email" value={newEmail} onChange={(e) => setNewEmail(e.target.value)} required placeholder="E-mail (para login e Esqueceu Senha)" className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white" />
            <input type="text" value={newPassword} onChange={(e) => setNewPassword(e.target.value)} required placeholder="Senha forte" className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white" />
            <select value={newRole} onChange={(e) => handleRoleSelect(e.target.value)} className="w-full rounded-lg border border-zinc-700 bg-zinc-900 px-3 py-2 text-white">
              {STORE_ROLES.map((r) => (
                <option key={r.code} value={String(r.code)}>
                  {r.label}
                </option>
              ))}
            </select>
            <div className="space-y-1.5 rounded-lg border border-zinc-800 bg-zinc-900 p-2.5">
              <div className="flex items-center justify-between">
                <span className="font-bold text-zinc-200">Módulos Liberados ({newModules.length})</span>
                <button type="button" onClick={() => setNewModules(STORE_PERMISSION_MODULES.map((m) => m.code))} className="text-[10px] font-bold text-red-400 underline">Todos</button>
              </div>
              <div className="max-h-52 space-y-1 overflow-y-auto pr-1">
                {STORE_PERMISSION_MODULES.map((m) => (
                  <label key={m.code} className="flex items-start gap-2 rounded bg-zinc-950 p-1.5">
                    <input type="checkbox" checked={newModules.includes(m.code)} onChange={() => toggleNewModule(m.code)} className="mt-0.5" />
                    <span>
                      <strong className="block text-[11px] text-zinc-100">{m.label}</strong>
                      <span className="block text-[10px] text-zinc-400">{m.description}</span>
                    </span>
                  </label>
                ))}
              </div>
            </div>
            <button type="submit" disabled={busy} className="w-full rounded-lg bg-red-600 py-2.5 text-sm font-semibold text-white hover:bg-red-700 disabled:opacity-50">
              {busy ? "Cadastrando..." : "Criar Usuário na Loja"}
            </button>
          </form>
        </div>
      </div>
    </div>
  );
}
