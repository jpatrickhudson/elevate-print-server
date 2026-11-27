import { z } from "zod";

export const printOptionsSchema = z.object({
  copies: z.number().int().min(1).max(50).default(1),
  color: z.enum(["color", "grayscale"]).default("color"),
  duplex: z.enum(["simplex", "long-edge", "short-edge"]).default("simplex"),
  paperSize: z.enum(["letter", "legal", "executive", "statement", "oficio", "4x6", "5x7", "5x8"]).default("letter"),
  inputTray: z.enum(["auto", "tray1", "tray2"]).default("auto"),
  orientation: z.enum(["auto", "portrait", "landscape"]).default("auto"),
  pageRange: z.string().max(80).regex(/^[0-9,\- ]*$/).default(""),
  collate: z.boolean().default(true),
});

export type PrintOptions = z.infer<typeof printOptionsSchema>;

export const extensionMimeTypes: Record<string, string> = {
  pdf: "application/pdf",
  docx: "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
  xlsx: "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
  pptx: "application/vnd.openxmlformats-officedocument.presentationml.presentation",
  jpg: "image/jpeg",
  jpeg: "image/jpeg",
  png: "image/png",
};

export const MAX_FILE_BYTES = 50 * 1024 * 1024;
export const HISTORY_DAYS = 90;
export const HISTORY_LIMIT = 100;
