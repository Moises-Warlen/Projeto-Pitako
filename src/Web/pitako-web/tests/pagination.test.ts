import test from "node:test";
import assert from "node:assert/strict";
import { getVisiblePageNumbers, LIST_PAGE_SIZE, paginateItems } from "../src/lib/pagination";

test("LIST_PAGE_SIZE defaults to 5 so 5 items fit on page 1 and 6th item starts page 2", () => {
  assert.equal(LIST_PAGE_SIZE, 5);

  const fiveItems = [1, 2, 3, 4, 5];
  const fiveResult = paginateItems(fiveItems, 1);
  assert.equal(fiveResult.totalPages, 1);
  assert.deepEqual(fiveResult.items, [1, 2, 3, 4, 5]);
  assert.equal(fiveResult.startIndex, 1);
  assert.equal(fiveResult.endIndex, 5);

  const sixItems = [1, 2, 3, 4, 5, 6];
  const page1 = paginateItems(sixItems, 1);
  assert.equal(page1.totalPages, 2);
  assert.deepEqual(page1.items, [1, 2, 3, 4, 5]);
  assert.equal(page1.startIndex, 1);
  assert.equal(page1.endIndex, 5);

  const page2 = paginateItems(sixItems, 2);
  assert.equal(page2.totalPages, 2);
  assert.equal(page2.currentPage, 2);
  assert.deepEqual(page2.items, [6]);
  assert.equal(page2.startIndex, 6);
  assert.equal(page2.endIndex, 6);
});

test("paginateItems clamps out-of-range pages cleanly after deletions", () => {
  const sevenItems = ["a", "b", "c", "d", "e", "f", "g"];
  const overflow = paginateItems(sevenItems, 99);
  assert.equal(overflow.currentPage, 2);
  assert.deepEqual(overflow.items, ["f", "g"]);

  const underflow = paginateItems(sevenItems, 0);
  assert.equal(underflow.currentPage, 1);
  assert.deepEqual(underflow.items, ["a", "b", "c", "d", "e"]);

  const empty = paginateItems([], 3);
  assert.equal(empty.totalPages, 1);
  assert.equal(empty.currentPage, 1);
  assert.equal(empty.startIndex, 0);
  assert.equal(empty.endIndex, 0);
  assert.deepEqual(empty.items, []);
});

test("getVisiblePageNumbers keeps endpoints and adjacent pages", () => {
  assert.deepEqual(getVisiblePageNumbers(1, 2), [1, 2]);
  assert.deepEqual(getVisiblePageNumbers(4, 8), [1, 3, 4, 5, 8]);
});
