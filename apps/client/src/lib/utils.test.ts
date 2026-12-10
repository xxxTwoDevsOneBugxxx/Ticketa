import { describe, it, expect } from "vitest";
import { cn, getInvisibleCount, getSkip, iconClass, rowLabel, seatKey } from "./utils";

describe("utils", () => {
  it("formats seat keys and row labels", () => {
    expect(seatKey(2, 5)).toBe("2-5");
    expect(rowLabel(0)).toBe("A");
    expect(rowLabel(3)).toBe("D");
  });

  it("calculates stadium bowl skips and invisible seat counts", () => {
    expect(getSkip(0, 6)).toBe(3);
    expect(getSkip(5, 6)).toBe(2);
    expect(getSkip(2, 6)).toBe(0);
    expect(getInvisibleCount(6)).toBe(10);
  });

  it("returns expected icon classes for form field states", () => {
    expect(iconClass("Required", true)).toBe("text-destructive");
    expect(iconClass(undefined, true)).toBe("text-emerald-500");
    expect(iconClass(undefined, false)).toBe("text-muted-foreground/30");
  });

  it("merges tailwind classes with cn", () => {
    expect(cn("px-2", "px-4", "text-sm")).toBe("px-4 text-sm");
  });
});
