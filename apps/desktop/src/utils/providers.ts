export function formatProviderName(provider: string): string {
  switch (provider.toLowerCase()) {
    case 'claude':
      return 'Claude Code';
    case 'codex':
      return 'Codex';
    case 'antigravity':
      return 'Antigravity';
    default:
      return provider.length > 0
        ? provider[0].toUpperCase() + provider.slice(1)
        : provider;
  }
}

export function formatProviderBadge(provider: string): string {
  switch (provider.toLowerCase()) {
    case 'claude':
      return 'CL';
    case 'codex':
      return 'CX';
    case 'antigravity':
      return 'AG';
    default:
      return provider.slice(0, 2).toUpperCase() || 'AI';
  }
}
