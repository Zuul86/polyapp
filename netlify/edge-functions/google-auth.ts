import type { Config, Context } from "@netlify/edge-functions";
import { createJwksCache, handleEdgeRequest, type EdgeEnv } from "./lib/auth-core.ts";

declare const Netlify: {
  env: {
    get(key: string): string | undefined;
  };
};

const jwksCache = createJwksCache();

export default async function googleAuth(request: Request, _context: Context): Promise<Response | undefined> {
  const env: EdgeEnv = {
    googleClientId: Netlify.env.get("GOOGLE_CLIENT_ID"),
    googleClientSecret: Netlify.env.get("GOOGLE_CLIENT_SECRET"),
    sessionSecret: Netlify.env.get("SESSION_SECRET"),
    allowedEmails: Netlify.env.get("ALLOWED_EMAILS"),
    sessionTtlSeconds: Netlify.env.get("SESSION_TTL_SECONDS"),
    dashboardApiOrigin: Netlify.env.get("DASHBOARD_API_ORIGIN"),
    dashboardApiProxySecret: Netlify.env.get("DASHBOARD_API_PROXY_SECRET"),
    googleAuthDevBypass: Netlify.env.get("GOOGLE_AUTH_DEV_BYPASS"),
  };

  return handleEdgeRequest(request, env, { jwksCache });
}

export const config: Config = {
  path: "/*",
  onError: "fail",
};
