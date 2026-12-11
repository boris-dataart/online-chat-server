export interface UserAgentSummary {
  browser: string;
  os: string | null;
}

/**
 * Turns the raw User-Agent the server stored into "Firefox on Windows". Deliberately small: it only
 * has to tell a user's own sessions apart, and the raw string stays available as a tooltip.
 * Order matters: Edge and Opera also claim to be Chrome, and Chrome also claims to be Safari.
 */
export function summarizeUserAgent(userAgent: string | null | undefined): UserAgentSummary {
  const ua = userAgent ?? '';
  return { browser: detectBrowser(ua), os: detectOs(ua) };
}

function detectBrowser(ua: string): string {
  if (/\bEdg(e|A|iOS)?\//.test(ua)) return 'Edge';
  if (/\b(OPR|Opera)\//.test(ua)) return 'Opera';
  if (/\b(Firefox|FxiOS)\//.test(ua)) return 'Firefox';
  if (/\b(Chrome|CriOS|Chromium)\//.test(ua)) return 'Chrome';
  if (/\bVersion\/[\d.]+.*\bSafari\//.test(ua)) return 'Safari';
  return 'Unknown browser';
}

function detectOs(ua: string): string | null {
  if (/\b(iPhone|iPad|iPod)\b/.test(ua)) return 'iOS';
  if (/\bAndroid\b/.test(ua)) return 'Android';
  if (/\bCrOS\b/.test(ua)) return 'ChromeOS';
  if (/\bWindows\b/.test(ua)) return 'Windows';
  if (/\bMac OS X\b|\bMacintosh\b/.test(ua)) return 'macOS';
  if (/\bLinux\b/.test(ua)) return 'Linux';
  return null;
}

export function formatUserAgent(summary: UserAgentSummary): string {
  return summary.os ? `${summary.browser} on ${summary.os}` : summary.browser;
}
