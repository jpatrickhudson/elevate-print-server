export type Bindings = {
  DB: D1Database;
  PRINT_FILES: R2Bucket;
  APP_BASE_URL: string;
  AGENCY_OIDC_DISCOVERY_URL: string;
  AGENCY_OIDC_CLIENT_ID: string;
  AGENCY_OIDC_CLIENT_SECRET: string;
  BETTER_AUTH_SECRET: string;
  PRINT_AGENT_TOKEN: string;
  PRINT_AGENCY_API_TOKEN: string;
};

export type Variables = {
  viewer: { id: string; email: string; name: string };
};

export type AppEnv = { Bindings: Bindings; Variables: Variables };
