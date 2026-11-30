export const LIST_PAGE_SIZE = 5;

export interface PaginatedSlice<T> {
  items: T[];
  currentPage: number;
  totalPages: number;
  totalItems: number;
  startIndex: number;
  endIndex: number;
}

/**
 * Slices a list into pages of `pageSize` items (default 5: the 6th item starts page 2),
 * clamping `requestedPage` safely within `[1, totalPages]`.
 */
export function paginateItems<T>(
  allItems: readonly T[],
  requestedPage: number,
  pageSize: number = LIST_PAGE_SIZE
): PaginatedSlice<T> {
  const safePageSize = Math.max(1, Math.floor(pageSize || LIST_PAGE_SIZE));
  const totalItems = allItems.length;
  const totalPages = Math.max(1, Math.ceil(totalItems / safePageSize));
  const parsedRequested = Number.isFinite(requestedPage) ? Math.floor(requestedPage) : 1;
  const currentPage = Math.max(1, Math.min(parsedRequested, totalPages));
  const offset = (currentPage - 1) * safePageSize;
  const items = allItems.slice(offset, offset + safePageSize);
  const startIndex = totalItems === 0 ? 0 : offset + 1;
  const endIndex = offset + items.length;

  return {
    items,
    currentPage,
    totalPages,
    totalItems,
    startIndex,
    endIndex
  };
}

/**
 * Returns the compact set of page numbers shown around `currentPage`.
 */
export function getVisiblePageNumbers(currentPage: number, totalPages: number): number[] {
  return Array.from({ length: Math.max(1, totalPages) }, (_, idx) => idx + 1).filter(
    (pg) => totalPages <= 5 || pg === 1 || pg === totalPages || Math.abs(pg - currentPage) <= 1
  );
}
