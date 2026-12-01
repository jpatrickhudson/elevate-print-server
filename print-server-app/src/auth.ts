import { betterAuth } from "better-auth";
import type { Bindings } from "./types";

export function createAuth(env: Bindings) {
  return betterAuth({
    appName: "Elevate Print Server",
    baseURL: env.APP_BASE_URL,
    secret: env.BETTER_AUTH_SECRET,
    database: env.DB,
    emailAndPassword: { enabled: true, minPasswordLength: 10, maxPasswordLength: 128 },
    session: { expiresIn: 8 * 60 * 60, updateAge: 60 * 60 },
    advanced: { useSecureCookies: new URL(env.APP_BASE_URL).protocol === "https:" },
  });
}
