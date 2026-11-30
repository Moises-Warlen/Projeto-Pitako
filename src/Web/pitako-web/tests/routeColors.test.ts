import test from "node:test";
import assert from "node:assert/strict";
import {
  assignExclusiveRouteColors,
  EXCLUSIVE_ROUTE_PALETTE,
  getOrderMarkerAppearance,
  isForbiddenStatusHue,
  ORDER_STATUS_VISUALS
} from "../src/lib/routeColors";

test("status visuals reserve Orange for received, Purple for in-prep, Green for ready", () => {
  assert.equal(ORDER_STATUS_VISUALS[1].fillHex, "#f97316");
  assert.equal(ORDER_STATUS_VISUALS[2].fillHex, "#f97316");
  assert.equal(ORDER_STATUS_VISUALS[3].fillHex, "#9333ea");
  assert.equal(ORDER_STATUS_VISUALS[4].fillHex, "#16a34a");
});

test("exclusive route palette never includes orange, purple, or green hues", () => {
  for (const hex of EXCLUSIVE_ROUTE_PALETTE) {
    assert.equal(
      isForbiddenStatusHue(hex),
      false,
      `Route palette color ${hex} collides with reserved orange/purple/green status hue`
    );
  }
});

test("assignExclusiveRouteColors never assigns duplicate colors even beyond base palette", () => {
  const runs = Array.from({ length: 20 }, (_, i) => ({
    id: `run-${i + 1}`,
    courierId: `courier-${i + 1}`
  }));

  const assigned = assignExclusiveRouteColors(runs);
  const colors = Object.values(assigned);

  assert.equal(colors.length, 20);
  assert.equal(new Set(colors).size, 20, "Two simultaneous active routes shared the same color");
  for (const color of colors) {
    assert.equal(isForbiddenStatusHue(color), false, `Overflow color ${color} uses forbidden status hue`);
  }
});

test("assignExclusiveRouteColors keeps active route colors consistent and frees ended routes", () => {
  const step1 = assignExclusiveRouteColors([
    { id: "run-a", courierId: "c1" },
    { id: "run-b", courierId: "c2" }
  ]);
  const colorA = step1["run-a"];
  const colorB = step1["run-b"];
  assert.notEqual(colorA, colorB);

  // run-b remains active while run-a ended; run-c starts and may reuse released colorA safely
  const step2 = assignExclusiveRouteColors(
    [
      { id: "run-b", courierId: "c2" },
      { id: "run-c", courierId: "c3" }
    ],
    step1
  );

  assert.equal(step2["run-a"], undefined, "Completed route should be released from color map");
  assert.equal(step2["run-b"], colorB, "Active route must keep its consistent exclusive color");
  assert.ok(step2["run-c"], "New route must receive an exclusive color");
  assert.notEqual(step2["run-c"], step2["run-b"]);
});

test("getOrderMarkerAppearance reflects real status colors, exclusive route rings, and omits unassigned courier names", () => {
  const unassignedReceived = getOrderMarkerAppearance(1, null);
  assert.equal(unassignedReceived.fillHex, "#f97316");
  assert.equal(unassignedReceived.courierName, null);
  assert.equal(unassignedReceived.ringHex, null);

  const inPrepAssigned = getOrderMarkerAppearance(3, {
    runId: "run-1",
    runCode: "ROT-001",
    courierId: "c1",
    courierName: "Diego Moto",
    routeColor: "#0284c7",
    stopSequence: 1,
    runStatus: "Assigned"
  });
  assert.equal(inPrepAssigned.fillHex, "#9333ea");
  assert.equal(inPrepAssigned.ringHex, "#0284c7");
  assert.equal(inPrepAssigned.courierName, "Diego Moto");

  const readyAssigned = getOrderMarkerAppearance(4, {
    runId: "run-1",
    runCode: "ROT-001",
    courierId: "c1",
    courierName: "Diego Moto",
    routeColor: "#0284c7",
    stopSequence: 1,
    runStatus: "Assigned"
  });
  assert.equal(readyAssigned.fillHex, "#16a34a");
  assert.equal(readyAssigned.ringHex, "#0284c7");

  const dispatched = getOrderMarkerAppearance(5, {
    runId: "run-1",
    runCode: "ROT-001",
    courierId: "c1",
    courierName: "Diego Moto",
    routeColor: "#e11d48",
    stopSequence: 1,
    runStatus: "InTransit"
  });
  assert.equal(dispatched.fillHex, "#e11d48");
});
