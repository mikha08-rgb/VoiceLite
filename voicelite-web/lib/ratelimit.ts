import { Ratelimit } from '@upstash/ratelimit';
import { Redis } from '@upstash/redis';
import { describeError } from '@/lib/logger';

/**
 * Rate limiting configuration for VoiceLite API endpoints.
 * Uses Upstash Redis for distributed rate limiting across Vercel instances.
 */

// Check if Upstash is configured
// Using REST API credentials (UPSTASH_REDIS_REST_URL and UPSTASH_REDIS_REST_TOKEN)
const isConfigured = Boolean(
  process.env.UPSTASH_REDIS_REST_URL && process.env.UPSTASH_REDIS_REST_TOKEN
);

// Export for use in routes that need to know if rate limiting is properly configured
export const isUpstashConfigured = isConfigured;

// LONG-TERM FIX: Log warning when Upstash is not configured
// This makes it obvious in production logs that rate limiting is in degraded mode
if (!isConfigured && process.env.NODE_ENV === 'production') {
  console.warn(
    '[RATE-LIMIT WARNING] Upstash Redis not configured. ' +
    'Using in-memory fallback with lenient limits. ' +
    'Configure UPSTASH_REDIS_REST_URL and UPSTASH_REDIS_REST_TOKEN for proper rate limiting.'
  );
}

// Create Redis client (only if configured)
const redis = isConfigured
  ? new Redis({
      url: process.env.UPSTASH_REDIS_REST_URL!,
      token: process.env.UPSTASH_REDIS_REST_TOKEN!,
    })
  : null;

/**
 * Email resend rate limiter: 3 requests per hour per IP
 * Used for /api/licenses/retrieve to prevent enumeration and spam
 */
export const emailResendRateLimit = redis
  ? new Ratelimit({
      redis,
      limiter: Ratelimit.slidingWindow(3, '1 h'),
      analytics: true,
      prefix: 'ratelimit:email-resend',
    })
  : null;

/**
 * Checkout rate limiter: 5 requests per hour per IP
 * Used for /api/checkout to prevent spammable Stripe session creation
 */
export const checkoutRateLimit = redis
  ? new Ratelimit({
      redis,
      limiter: Ratelimit.slidingWindow(5, '1 h'),
      analytics: true,
      prefix: 'ratelimit:checkout',
    })
  : null;

/**
 * License validation multi-layer rate limiting (prevents brute force attacks)
 * Layer 1: IP-based (30/hour per IP) - allows retries for typos, NAT/VPN users
 * Layer 2: License key-based (30/hour per key)
 *
 * There is deliberately no limit shared by all callers: a few addresses sending made-up
 * keys could use it up and block every customer's activation.
 *
 * Guessing stays hopeless without one. A VL- key is 18 characters of nanoid's 64-symbol
 * alphabet, upper-cased, so even the likeliest key has a chance of 1 in 32^18 = 2^90.
 * A million addresses at 30 guesses an hour make about 2^38 guesses a year; against
 * a thousand licenses that finds one with a chance of about 2^-42 per year.
 * (Older UUID keys: 122 random bits, assuming they were random version 4 UUIDs.)
 */
export const licenseValidationIpRateLimit = redis
  ? new Ratelimit({
      redis,
      limiter: Ratelimit.slidingWindow(30, '1 h'),
      analytics: true,
      prefix: 'ratelimit:license-validation:ip',
    })
  : null;

export const licenseValidationKeyRateLimit = redis
  ? new Ratelimit({
      redis,
      limiter: Ratelimit.slidingWindow(30, '1 h'),
      analytics: true,
      prefix: 'ratelimit:license-validation:key',
    })
  : null;

/**
 * Helper to check rate limit and return appropriate response
 * CRITICAL-3 FIX: Changed from fail-open to fail-closed with in-memory fallback
 *
 * @param identifier - User identifier (email, userId, etc.)
 * @param limiter - Rate limiter instance (Upstash)
 * @param fallbackLimiter - In-memory fallback limiter (used when Upstash unavailable)
 * @returns { allowed: boolean, limit: number, remaining: number, reset: Date }
 */
export async function checkRateLimit(
  identifier: string,
  limiter: Ratelimit | null,
  fallbackLimiter?: InMemoryRateLimiter
): Promise<{
  allowed: boolean;
  limit: number;
  remaining: number;
  reset: Date;
}> {
  // CRITICAL-3 FIX: If Upstash not configured, use in-memory fallback (fail-closed, not fail-open)
  if (!limiter) {
    if (fallbackLimiter) {
      console.warn('Rate limiting: Upstash not configured, using in-memory fallback');
      const allowed = await fallbackLimiter.check(identifier);
      return {
        allowed,
        limit: fallbackLimiter.maxRequests,
        remaining: allowed ? fallbackLimiter.maxRequests - 1 : 0,
        reset: new Date(Date.now() + fallbackLimiter.windowMs),
      };
    }
    // No fallback provided - fail closed with stricter default limits
    console.warn('Rate limiting: No Upstash or fallback configured, applying strict default limit');
    return {
      allowed: false,
      limit: 1,
      remaining: 0,
      reset: new Date(Date.now() + 3600000),
    };
  }

  try {
    const { success, limit, remaining, reset } = await limiter.limit(identifier);

    return {
      allowed: success,
      limit,
      remaining,
      reset: new Date(reset),
    };
  } catch (error) {
    // CRITICAL-3 FIX: If Redis fails, use fallback limiter instead of allowing through
    // Upstash's errors end in ", command was: [...]", which holds the identifier: a license key
    // or an IP address.
    console.error('Rate limiting failed (Redis unreachable), using fallback:', describeError(error).split(', command was:')[0]);

    if (fallbackLimiter) {
      const allowed = await fallbackLimiter.check(identifier);
      return {
        allowed,
        limit: fallbackLimiter.maxRequests,
        remaining: allowed ? fallbackLimiter.maxRequests - 1 : 0,
        reset: new Date(Date.now() + fallbackLimiter.windowMs),
      };
    }

    // No fallback - fail closed
    console.error('No fallback limiter available, blocking request');
    return {
      allowed: false,
      limit: 1,
      remaining: 0,
      reset: new Date(Date.now() + 3600000),
    };
  }
}

/**
 * Simple async lock for preventing race conditions in concurrent access
 * HIGH-2 FIX: Added to prevent rate limit bypass when multiple requests arrive simultaneously
 */
class AsyncLock {
  private locked = false;
  private waitQueue: (() => void)[] = [];

  async acquire(): Promise<void> {
    if (!this.locked) {
      this.locked = true;
      return;
    }

    return new Promise<void>(resolve => {
      this.waitQueue.push(resolve);
    });
  }

  release(): void {
    const next = this.waitQueue.shift();
    if (next) {
      next();
    } else {
      this.locked = false;
    }
  }
}

/**
 * In-memory fallback rate limiter (not recommended for production with multiple instances)
 * Used as fallback when Upstash is not configured
 * CRITICAL-3 FIX: Made properties public for access in checkRateLimit
 * HIGH-2 FIX: Added async lock for thread-safe access in concurrent requests
 */
export class InMemoryRateLimiter {
  private requests: Map<string, { count: number; resetAt: number }> = new Map();
  private lock = new AsyncLock();
  public readonly maxRequests: number;
  public readonly windowMs: number;

  constructor(maxRequests: number, windowMs: number) {
    this.maxRequests = maxRequests;
    this.windowMs = windowMs;
  }

  async check(identifier: string): Promise<boolean> {
    // HIGH-2 FIX: Acquire lock to prevent race conditions
    // Without this, concurrent requests could both read count=2, both pass,
    // and both increment to count=3, bypassing the limit
    await this.lock.acquire();

    try {
      const now = Date.now();
      const record = this.requests.get(identifier);

      if (!record || now > record.resetAt) {
        this.requests.set(identifier, {
          count: 1,
          resetAt: now + this.windowMs,
        });
        return true;
      }

      if (record.count >= this.maxRequests) {
        return false;
      }

      record.count++;
      return true;
    } finally {
      this.lock.release();
    }
  }

  // Cleanup old entries periodically
  async cleanup(): Promise<void> {
    await this.lock.acquire();
    try {
      const now = Date.now();
      for (const [key, record] of this.requests.entries()) {
        if (now > record.resetAt) {
          this.requests.delete(key);
        }
      }
    } finally {
      this.lock.release();
    }
  }
}

// Fallback limiters (in-memory, single-instance only)
export const fallbackEmailResendLimit = new InMemoryRateLimiter(3, 60 * 60 * 1000); // 3/hour
export const fallbackCheckoutLimit = new InMemoryRateLimiter(5, 60 * 60 * 1000); // 5/hour

// Fallback limiters for license validation
// LONG-TERM FIX: Higher limits than Redis because in-memory fallback is per-instance and unreliable
// When Upstash is not configured, we use lenient limits to avoid blocking legitimate users
// Real protection comes from database-level activation limits (3 devices max)
export const fallbackLicenseValidationIpLimit = new InMemoryRateLimiter(100, 60 * 60 * 1000); // 100/hour per IP (lenient)
export const fallbackLicenseValidationKeyLimit = new InMemoryRateLimiter(100, 60 * 60 * 1000); // 100/hour per key (lenient)

// Cleanup fallback limiters every 10 minutes
// HIGH-2 FIX: Updated to use async cleanup methods
if (!isConfigured) {
  setInterval(async () => {
    await Promise.all([
      fallbackEmailResendLimit.cleanup(),
      fallbackCheckoutLimit.cleanup(),
      fallbackLicenseValidationIpLimit.cleanup(),
      fallbackLicenseValidationKeyLimit.cleanup(),
    ]);
  }, 10 * 60 * 1000);
}
