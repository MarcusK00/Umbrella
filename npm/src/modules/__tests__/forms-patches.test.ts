import { z } from "zod";
import {
  formsToolPatches,
  keepSavedFormValues,
  updateFormKeepsSavedValuesPatch,
} from "../forms-patches.js";

const echo = async (args: Record<string, unknown>) => args;

describe("update-form keeps saved values", () => {
  const saved = {
    id: "f", name: "Saved", created: "2026-11-18T07:01:12.163Z", createdBy: 1, updated: "x", updatedBy: 1,
    concurrencyToken: "1", daysToRetainApprovedRecordsFor: 365, pages: [{ saved: true }],
  };
  const keys = ["id", "name", "created", "createdBy", "updated", "updatedBy", "concurrencyToken", "daysToRetainApprovedRecordsFor", "pages", "cssClass"];

  it("copies left-out keys from the saved form, but not the caller's own or server-set ones", () => {
    expect(keepSavedFormValues({ id: "f", name: "New", pages: [] }, saved, keys)).toEqual({
      id: "f", name: "New", pages: [], created: "2026-11-18T07:01:12.163Z", createdBy: 1, daysToRetainApprovedRecordsFor: 365,
    });
  });

  it("keeps a value the caller sent, even a falsy one", () => {
    expect(keepSavedFormValues({ id: "f", pages: [], daysToRetainApprovedRecordsFor: 0 }, saved, keys).daysToRetainApprovedRecordsFor).toBe(0);
  });

  it("reads the saved form with the product client before calling the tool", async () => {
    const calls: unknown[][] = [];
    const getFormById = async (...args: unknown[]) => {
      calls.push(args);
      return { status: 200, data: saved };
    };
    const handler = updateFormKeepsSavedValuesPatch.handler!(echo, { createApiClient: () => ({ getFormById }), inputKeys: keys });
    const result = (await handler({ id: "f", name: "New", pages: [] })) as Record<string, unknown>;
    expect(calls).toHaveLength(1);
    expect(calls[0].slice(0, 2)).toEqual(["f", {}]);
    expect(result.created).toBe("2026-11-18T07:01:12.163Z");
    expect(result.createdBy).toBe(1);
  });

  it("calls the tool unchanged when the saved form can't be read", async () => {
    const failing = updateFormKeepsSavedValuesPatch.handler!(echo, {
      createApiClient: () => ({ getFormById: async () => { throw new Error("down"); } }),
      inputKeys: keys,
    });
    expect(await failing({ id: "f", pages: [] })).toEqual({ id: "f", pages: [] });
    const notFound = updateFormKeepsSavedValuesPatch.handler!(echo, {
      createApiClient: () => ({ getFormById: async () => ({ status: 404, data: { title: "Not found" } }) }),
      inputKeys: keys,
    });
    expect(await notFound({ id: "f", pages: [] })).toEqual({ id: "f", pages: [] });
  });

  it("says so in the description", () => {
    expect(updateFormKeepsSavedValuesPatch.description!("Replaces a form.")).toBe(
      "Replaces a form. Top-level settings you leave out keep the form's current values.",
    );
  });
});
