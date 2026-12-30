/** The query that names a space's server or tool; nothing for one that works everywhere. */
export const placeQuery = (space: string | null) => (space ? `?${new URLSearchParams({ space })}` : '');
