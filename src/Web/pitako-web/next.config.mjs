/** @type {import('next').NextConfig} */
const rawApiOrigin = process.env.NEXT_PUBLIC_API_URL || process.env.NEXT_PUBLIC_API_BASE_URL || "http://localhost:5000";
const apiOrigin = rawApiOrigin.trim().replace(/[,;\s/]+$/g, "") || "http://localhost:5000";
const wsOrigin = apiOrigin.replace(/^http/i, "ws");
const isDev = process.env.NODE_ENV === "development";

const cspDirectives = [
  "default-src 'self'",
  "base-uri 'self'",
  "form-action 'self'",
  "frame-ancestors 'self'",
  "object-src 'none'",
  isDev
    ? "script-src 'self' 'unsafe-inline' 'unsafe-eval' https://sdk.mercadopago.com"
    : "script-src 'self' 'unsafe-inline' https://sdk.mercadopago.com",
  "style-src 'self' 'unsafe-inline'",
  `img-src 'self' data: blob: ${apiOrigin} https:`,
  "font-src 'self' data:",
  `connect-src 'self' ${apiOrigin} ${wsOrigin} http://127.0.0.1:18450 http://localhost:18450 https://nominatim.openstreetmap.org https://router.project-osrm.org https://maps.googleapis.com https://api.mercadopago.com https://sdk.mercadopago.com https://*.mercadopago.com ${isDev ? "ws://localhost:* http://localhost:*" : ""}`.trim(),
  "frame-src 'self' https://sdk.mercadopago.com https://*.mercadopago.com",
  "media-src 'self' data: blob:",
].join("; ");

const securityHeaders = [
  { key: "X-Frame-Options", value: "SAMEORIGIN" },
  { key: "X-Content-Type-Options", value: "nosniff" },
  { key: "Referrer-Policy", value: "strict-origin-when-cross-origin" },
  { key: "X-XSS-Protection", value: "0" },
  { key: "Permissions-Policy", value: "camera=(self), microphone=(), geolocation=(self)" },
  { key: "Content-Security-Policy", value: cspDirectives },
  ...(!isDev ? [{ key: "Strict-Transport-Security", value: "max-age=31536000; includeSubDomains" }] : []),
];

const nextConfig = {
  reactStrictMode: true,
  poweredByHeader: false,
  async headers() {
    return [
      {
        source: "/(.*)",
        headers: securityHeaders,
      },
    ];
  },
};

export default nextConfig;
