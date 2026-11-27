import { betterAuth } from "better-auth";
import { genericOAuth } from "better-auth/plugins";
import type { Bindings } from "./types";

export function createAuth(env: Bindings) {
  if (!env.AGENCY_OIDC_DISCOVERY_URL || !env.AGENCY_OIDC_CLIENT_ID || !env.AGENCY_OIDC_CLIENT_SECRET) {
    throw new Error("Agency OpenID Connect settings are not configured.");
  }

  return betterAuth({
    appName: "Elevate Print Server",
    baseURL: env.APP_BASE_URL,
    secret: env.BETTER_AUTH_SECRET,
    database: env.DB,
    emailAndPassword: { enabled: false },
    user: {
      validateUserInfo: ({ user, source }) => {
        if (source.oauth?.providerId !== "agency") return;
        const profile = source.oauth.profile as Record<string, unknown> | undefined;
        const role = profile?.elevate_role;
        if (profile?.email_verified !== true || !["owner", "admin", "member"].includes(String(role))) {
          return {
            error: "agency_account_not_eligible",
            errorDescription: "Use an active, verified Elevate team account to access Print Server.",
          };
        }
        if (!user.email) {
          return { error: "agency_email_missing", errorDescription: "The agency account did not provide an email address." };
        }
      },
    },
    plugins: [
      genericOAuth({
        config: [{
          providerId: "agency",
          discoveryUrl: env.AGENCY_OIDC_DISCOVERY_URL,
          clientId: env.AGENCY_OIDC_CLIENT_ID,
          clientSecret: env.AGENCY_OIDC_CLIENT_SECRET,
          scopes: ["openid", "profile", "email", "elevate.print"],
          pkce: true,
          disableProviderLogout: true,
        }],
      }),
    ],
    session: { expiresIn: 8 * 60 * 60, updateAge: 60 * 60 },
    advanced: { useSecureCookies: new URL(env.APP_BASE_URL).protocol === "https:" },
  });
}
