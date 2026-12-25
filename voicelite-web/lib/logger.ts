/**
 * Server-side logger utility for VoiceLite web backend
 * Environment-aware, with automatic sensitive data redaction
 */

type LogContext = Record<string, unknown>;

enum LogLevel {
  Debug = 0,
  Info = 1,
  Warning = 2,
  Error = 3,
}

// Production: warn/error only, Development: all levels
const MIN_LOG_LEVEL = process.env.NODE_ENV === 'production'
  ? LogLevel.Warning
  : LogLevel.Debug;

const SENSITIVE_KEYS = ['licenseKey', 'password', 'token', 'secret', 'apiKey', 'authorization', 'webhookSecret', 'email', 'machineId', 'machineHash', 'ip'];

/** Removes license keys, API keys and full email addresses from free text. */
function scrub(text: string): string {
  return text
    .replace(/VL(-[\w-]{6}){3}/gi, '<key>')
    .replace(/[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}/gi, '<key>') // legacy license key format
    .replace(/\b(re|sk|rk|whsec)_\w{8,}/g, '<key>')
    .replace(/[^\s<>"(),;:/]+@[^\s<>"(),;:/]+/g, '<email>');
}

/**
 * "name: message" for logs and license events. Resend returns plain objects, not
 * Error instances, and String() turns those into "[object Object]".
 */
export function describeError(error: unknown): string {
  if (typeof error !== 'object' || error === null) return scrub(String(error));
  const { name, message } = error as { name?: unknown; message?: unknown };
  if (typeof message !== 'string') return `Unknown error (fields: ${Object.keys(error).join(', ')})`;
  return scrub(`${typeof name === 'string' && name ? name : 'Error'}: ${message}`);
}

function redactSensitive(obj: LogContext): LogContext {
  const result: LogContext = {};
  for (const [key, value] of Object.entries(obj)) {
    const lowerKey = key.toLowerCase();
    if (SENSITIVE_KEYS.some(sk => lowerKey.includes(sk.toLowerCase()))) {
      result[key] = '<redacted>';
    } else if (value instanceof Error) {
      result[key] = describeError(value);
    } else if (Array.isArray(value)) {
      result[key] = value.map(item =>
        typeof item === 'object' && item !== null
          ? redactSensitive(item as LogContext)
          : item
      );
    } else if (typeof value === 'object' && value !== null) {
      result[key] = redactSensitive(value as LogContext);
    } else {
      result[key] = value;
    }
  }
  return result;
}

function formatContext(context?: LogContext): string {
  if (!context || Object.keys(context).length === 0) return '';
  return ' ' + JSON.stringify(redactSensitive(context));
}

function log(level: LogLevel, message: string, context?: LogContext) {
  if (level < MIN_LOG_LEVEL) return;

  const timestamp = new Date().toISOString();
  const levelStr = LogLevel[level].toUpperCase().padEnd(5);
  const formatted = `[${timestamp}] [${levelStr}] ${message}${formatContext(context)}`;

  switch (level) {
    case LogLevel.Error:
      console.error(formatted);
      break;
    case LogLevel.Warning:
      console.warn(formatted);
      break;
    default:
      console.log(formatted);
  }
}

export const logger = {
  debug: (message: string, context?: LogContext) => log(LogLevel.Debug, message, context),
  info: (message: string, context?: LogContext) => log(LogLevel.Info, message, context),
  warn: (message: string, context?: LogContext) => log(LogLevel.Warning, message, context),
  error: (message: string, error?: Error | unknown, context?: LogContext) => {
    const errorContext: LogContext = {
      ...context,
      error: error instanceof Error
        ? { message: describeError(error), stack: scrub(error.stack ?? '') }
        : describeError(error),
    };
    log(LogLevel.Error, message, errorContext);
  },
};
