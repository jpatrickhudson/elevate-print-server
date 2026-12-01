export type Bindings = {
  DB: D1Database;
  PRINT_FILES: R2Bucket;
  PRINT_AGENT_TOKEN: string;
  PRINT_SETUP_CODE: string;
  PRINT_AGENCY_API_TOKEN: string;
};

export type AppEnv = {
  Bindings: Bindings;
  Variables: { user: PrintUser; sessionId: string };
};

export type PrintUser = {
  id: string;
  email: string;
  name: string;
};

export type PrintOptions = {
  copies: number;
  color: "color" | "grayscale";
  duplex: "simplex" | "long-edge" | "short-edge";
  paperSize: string;
  inputTray: string;
  orientation: "portrait" | "landscape";
  pageRange: string;
  collate: boolean;
};
