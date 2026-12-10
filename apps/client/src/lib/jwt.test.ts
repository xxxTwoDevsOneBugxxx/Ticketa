import { describe, it, expect } from "vitest";
import { getUserFromToken } from "./jwt";

function makeToken(payload: Record<string, unknown>): string {
  const header = btoa(JSON.stringify({ alg: "HS256", typ: "JWT" }));
  const body = btoa(JSON.stringify(payload));
  return `${header}.${body}.signature`;
}

describe("getUserFromToken", () => {
  it("extracts user info with a single role", () => {
    const token = makeToken({
      uid: "user-1",
      name: "Moamen",
      email: "moamen@example.com",
      role: "User",
      exp: 9999999999,
    });

    expect(getUserFromToken(token)).toEqual({
      id: "user-1",
      name: "Moamen",
      email: "moamen@example.com",
      roles: ["User"],
    });
  });

  it("extracts user info with multiple roles", () => {
    const token = makeToken({
      uid: "admin-1",
      name: "Admin",
      email: "admin@example.com",
      role: ["Admin", "Staff"],
      exp: 9999999999,
    });

    expect(getUserFromToken(token)?.roles).toEqual(["Admin", "Staff"]);
  });

  it("defaults roles to empty array when role claim is missing", () => {
    const token = makeToken({
      uid: "user-2",
      name: "Guest",
      email: "guest@example.com",
      exp: 9999999999,
    });

    expect(getUserFromToken(token)?.roles).toEqual([]);
  });

  it("returns null for malformed tokens", () => {
    expect(getUserFromToken("invalid-token")).toBeNull();
    expect(getUserFromToken("a.!!!not-base64!!!.c")).toBeNull();
  });
});
