# Guia de Deploy em Produção — VPS Linux (2 GB RAM) + Vercel + Portainer + Uptime Kuma + Evolution API

Arquitetura desenhada para **VPS Linux 2 vCPUs / 2 GB RAM / 60 GB SSD** rodando **24/7 sem limite de horas**:
- **Frontend (`pitako-web`)**: na **Vercel** conectado direto ao GitHub (zero uso de RAM da VPS).
- **VPS (Stack Infra)** em [docker-compose.infra.yml](../deploy/vps/docker-compose.infra.yml): **Portainer CE**, **Uptime Kuma** e **Caddy** (HTTPS automático Let's Encrypt + WebSocket SignalR).
- **VPS (Stack Pitako)** em [docker-compose.yml](../docker-compose.yml): **PostgreSQL 16**, **Pitako.Api (.NET 8)** e **Evolution API v2** (WhatsApp).

---

## 1. Preparar a VPS Ubuntu 24.04 / 22.04 LTS (via SSH)

Conecte como `root` ou usuário com `sudo` e execute:

```bash
# 1) Atualizar sistema e utilitários
sudo apt update && sudo apt upgrade -y
sudo apt install -y curl git ufw

# 2) Criar 2 GB de Swap (importante para segurança em VPS de 2 GB RAM)
sudo fallocate -l 2G /swapfile
sudo chmod 600 /swapfile
sudo mkswap /swapfile
sudo swapon /swapfile
echo '/swapfile none swap sw 0 0' | sudo tee -a /etc/fstab

# 3) Configurar Firewall (libera apenas SSH, HTTP e HTTPS; Portainer e Uptime Kuma ficam atrás do Caddy)
sudo ufw allow OpenSSH
sudo ufw allow 80/tcp
sudo ufw allow 443/tcp
sudo ufw allow 443/udp
sudo ufw --force enable

# 4) Instalar Docker Engine + Docker Compose plugin
curl -fsSL https://get.docker.com | sudo sh
sudo usermod -aG docker $USER
```

Feche e abra o SSH novamente (para aplicar o grupo `docker`).

---

## 2. Configurar os Domínios (DNS)

No painel DNS do seu domínio (ex.: Cloudflare — **deixe a nuvem cinza/DNS Only** inicialmente ou SSL **Full Strict** após gerar certificado):
Crie **3 registros `A`** apontando para o **IP público da sua VPS**:
- `api.seudominio.com.br` → IP da VPS
- `portainer.seudominio.com.br` → IP da VPS
- `status.seudominio.com.br` → IP da VPS

---

## 3. Subir a Infraestrutura (Portainer + Uptime Kuma + Caddy)

```bash
# Clonar repositório na VPS
cd /opt
sudo git clone https://github.com/Moises-Warlen/Projeto-Pitako.git pitako
sudo chown -R $USER:$USER /opt/pitako
cd /opt/pitako

# Criar rede Docker compartilhada
docker network create pitako_net

# Configurar variáveis do ambiente
cp deploy/vps/.env.example deploy/vps/.env
nano deploy/vps/.env
```

Preencha todas as senhas e domínios no `deploy/vps/.env` (dica: use `openssl rand -hex 32` para gerar `JWT_SIGNING_KEY`, `DATA_ENCRYPTION_PASSPHRASE` e `EVOLUTION_API_KEY`).

Suba a infra:

```bash
docker compose -f deploy/vps/docker-compose.infra.yml --env-file deploy/vps/.env up -d
```

Em ~30 segundos:
- Acesse **`https://portainer.seudominio.com.br`** imediatamente e crie o usuário administrador do **Portainer**.
- Acesse **`https://status.seudominio.com.br`** e crie o usuário do **Uptime Kuma**.

---

## 4. Subir Backend (`PostgreSQL + Pitako.Api + Evolution API`) pelo Portainer

*(Antes de subir `Pitako.Api`, note que o workflow [docker-api-ghcr.yml](../.github/workflows/docker-api-ghcr.yml) publica a imagem pronta no GitHub Container Registry `ghcr.io` a cada push na `main` — assim a VPS de 2 GB não precisa gastar memória compilando `.NET`! Se seu pacote no GHCR for privado, faça `docker login ghcr.io` na VPS ou adicione o registry no Portainer; ou use build local via `docker compose up -d --build`.)*

No **Portainer**:
1. Vá em **Stacks → + Add stack**.
2. Nome: `pitako-app`.
3. Escolha **Repository**:
   - **Repository URL:** `https://github.com/Moises-Warlen/Projeto-Pitako`
   - **Reference:** `refs/heads/main`
   - **Compose path:** `docker-compose.yml`
4. Em **Environment variables**, carregue/preencha as variáveis de `deploy/vps/.env` (ou clique em *Load variables from .env file* selecionando `deploy/vps/.env`).
5. Clique em **Deploy the stack**.

Teste a saúde da API:
```bash
curl https://api.seudominio.com.br/health
```
Deve retornar `"status":"Healthy"` e `"database":"reachable"`.

---

## 5. Monitorar Endpoints no Uptime Kuma

Em `https://status.seudominio.com.br`:
1. **API Health + Banco:** Tipo `HTTP(s) - Keyword`, URL `https://api.seudominio.com.br/health`, Keyword `"database":"reachable"`, intervalo `60s`.
2. **Cardápio Público / Estabelecimento:** URL `https://api.seudominio.com.br/api/v1/public/store/acai-demo` (ou o slug de uma loja ativa).
3. **Frontend Vercel:** URL `https://projeto-pitako.vercel.app/`.
4. Configure alertas no Telegram/Discord/E-mail/WhatsApp direto nas notificações do Uptime Kuma.

---

## 6. Apontar o Frontend na Vercel para a VPS

No painel da **Vercel** (`Settings → Environment Variables`):
1. Altere `NEXT_PUBLIC_API_URL` para **`https://api.seudominio.com.br`** (sem barra no final).
2. Faça **Redeploy** na Vercel (necessário porque `NEXT_PUBLIC_API_URL` entra em `next.config.mjs` e no build do cliente).
3. Garanta que `CORS_ALLOWED_ORIGINS` na stack do Portainer inclui a URL exata da Vercel (ex.: `https://projeto-pitako.vercel.app`).

---

## 7. Conectar WhatsApp (Evolution API) no Painel Master

Como `pitako-api` já recebe `PITAKO_WA_BRIDGE_URL=http://evolution-api:8080` e `PITAKO_WA_BRIDGE_APIKEY=${EVOLUTION_API_KEY}`:
- As lojas conectam direto no painel `/admin → Bot WhatsApp & IA → Conectar via QR Code`, usando rede interna do Docker entre `pitako-api` e `evolution-api` com latência quase zero.
