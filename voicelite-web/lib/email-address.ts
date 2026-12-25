import { domainToASCII } from 'node:url';

/**
 * Trims an address and checks only that it is plausible. Stripe has already
 * validated the buyer's address, so a stricter pattern here can only lose paid
 * orders. A non-ASCII domain is stored as punycode, which is also what browsers
 * submit from an email input, so later lookups match.
 */
export function normalizeEmail(value: unknown): string | null {
  if (typeof value !== 'string') return null;
  const email = value.trim();
  if (email.length > 320 || !/^[^\s\p{Cc}<>,;:]+@[^\s\p{Cc}<>,;:]+$/u.test(email)) return null;

  const at = email.lastIndexOf('@');
  const domain = email.slice(at + 1);
  if (/^[\x00-\x7F]+$/.test(domain)) return email;
  return `${email.slice(0, at)}@${domainToASCII(domain) || domain}`;
}
