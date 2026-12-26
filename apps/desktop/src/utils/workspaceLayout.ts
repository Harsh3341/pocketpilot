export function workspaceLayoutKey(workspaceId: string | null | undefined, name: string): string {
  return workspaceId ? `pocketpilot.layout.${encodeURIComponent(workspaceId)}.${name}` : `pocketpilot.${name}`;
}

export function readWorkspaceLayoutValue(
  workspaceId: string | null | undefined,
  name: string,
  legacyKey: string,
): string | null {
  try {
    return (workspaceId ? window.localStorage.getItem(workspaceLayoutKey(workspaceId, name)) : null)
      ?? window.localStorage.getItem(legacyKey);
  } catch {
    return null;
  }
}

export function writeWorkspaceLayoutValue(workspaceId: string | null | undefined, name: string, value: string): void {
  try {
    window.localStorage.setItem(workspaceLayoutKey(workspaceId, name), value);
  } catch {
    // Ignore storage quota or sandbox errors.
  }
}
