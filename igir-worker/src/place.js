// Putting a game that's a folder, such as a PS3 game's or a Vita game's, into the library whole: igir files files
// by a DAT, and such folders have no DAT, so they're kept exactly as they came, under the name the core gives them.

import fs from "node:fs/promises";
import path from "node:path";

import { LIBRARY, RequestError, STAGING, inside, relativeToLibrary } from "./paths.js";

/**
 * Moves a folder out of a staging folder into the library, as `folder/name`, and lists the files it holds. Refuses
 * when something is already there, so nothing in the library is ever replaced.
 * @param {{ stagingDirectory: string, from?: string, folder: string, name: string }} body
 *   `from` is the folder to place, relative to the staging folder; empty or missing for the staging folder itself.
 * @returns {{ files: string[] }} every file placed, relative to the library.
 */
export async function place({ stagingDirectory, from, folder, name } = {}) {
  const staging = inside(STAGING, stagingDirectory, "stagingDirectory");
  if (staging === STAGING) throw new RequestError("stagingDirectory must be a folder inside staging.");
  const source = from ? inside(staging, from, "from") : staging;
  if (typeof name !== "string" || name.length === 0 || name !== path.basename(name) || name === "." || name === "..") {
    throw new RequestError("name must be a folder name, without slashes.");
  }
  const parent = inside(LIBRARY, folder, "folder");
  const target = inside(parent, name, "name");
  const stat = await fs.stat(source).catch(() => null);
  if (!stat?.isDirectory()) throw new RequestError(`${from || stagingDirectory} isn't a folder in staging.`, 404);
  if (await fs.stat(target).catch(() => null)) throw new RequestError(`${relativeToLibrary(target)} is already in the library.`, 409);

  await fs.mkdir(parent, { recursive: true });
  try {
    await fs.rename(source, target);
  } catch (e) {
    if (e.code !== "EXDEV") throw e;
    // Staging is on another volume: copy, then delete.
    await fs.cp(source, target, { recursive: true, errorOnExist: true, force: false });
    await fs.rm(source, { recursive: true, force: true });
  }
  // The staging folder itself was moved: the core expects it to be there still, if empty.
  if (source === staging) await fs.mkdir(staging, { recursive: true });
  return { files: (await list(target)).map(relativeToLibrary).sort() };
}

async function list(folder) {
  const files = [];
  for (const entry of await fs.readdir(folder, { withFileTypes: true })) {
    const full = path.join(folder, entry.name);
    if (entry.isDirectory()) files.push(...(await list(full)));
    else if (entry.isFile()) files.push(full);
  }
  return files;
}
