// Signs in on the page that is open, for the sign_in tool. The browser server runs this beside the page and not in it,
// so that the page cannot answer for itself where it matters: its address and its frames are the browser's own word.
async (page, { origin, username, password, usernameRef, passwordRef }) => {
  const at = () => new URL(page.url()).origin;
  const refused = why => ({ refused: why, at: at() });
  if (at() !== origin) return refused('address');

  // Every field is looked at before anything is typed, and the same element is typed into.
  const fields = {};
  for (const [name, ref] of [['username', usernameRef], ['password', passwordRef]]) {
    if (!ref) continue;
    let field;
    try { field = await page.locator(`aria-ref=${ref}`).elementHandle({ timeout: 2000 }); }
    catch { return refused('ref'); }
    // What a frame holds may be anyone's, whatever the address above it says.
    if (await field.ownerFrame() !== page.mainFrame()) return refused('frame');
    fields[name] = field;
  }
  const secret = fields.password;
  if (secret && (((await secret.getAttribute('type')) || '').toLowerCase() !== 'password'
      || await secret.evaluate(element => element.tagName) !== 'INPUT'))
    return refused('type');
  if (at() !== origin) return refused('address');

  if (fields.username) {
    try { await fields.username.fill(username, { timeout: 2000 }); }
    catch { return refused('field'); }
  }

  // From here the password may be in the page, so an error, which would repeat it, is not passed on.
  try {
    if (secret) await secret.fill(password, { timeout: 2000 });
    await (secret || fields.username).press('Enter');
    // A press does not wait for what it starts, and a page slow to load is no failure.
    await page.waitForTimeout(1000);
    await page.waitForLoadState('load', { timeout: 10000 }).catch(() => {});

    const filled = async () => {
      const found = [];
      for (const frame of page.frames())
        for (const field of await frame.locator('input[type=password]').all())
          if (await field.inputValue({ timeout: 1000 })) found.push(field);
      // The field typed into may show its text by now. One that has left the page can still be read, and shows nothing.
      if (secret && await secret.evaluate(element => element.isConnected).catch(() => false)
          && await secret.inputValue({ timeout: 1000 }).catch(() => '')) found.push(secret);
      return found;
    };

    let left = [];
    for (let attempt = 0; attempt < 10; attempt++) {
      // A page on its way elsewhere may not be read for a moment.
      try { if (!(left = await filled()).length) break; }
      catch (error) { if (attempt === 9) throw error; }
      await page.waitForTimeout(500);
    }
    for (const field of left) {
      try { await field.fill('', { timeout: 1000 }); }
      // One the page has hidden cannot be typed into, and is emptied where it is.
      catch { await field.evaluate(element => { element.value = ''; }).catch(() => {}); }
    }
    if ((await filled()).length) return { unsure: true };
    // A field the page has taken away is emptied too, in case the page puts it back.
    if (secret) await secret.evaluate(element => { if (!element.isConnected) element.value = ''; }).catch(() => {});

    const now = new URL(page.url());
    return { address: now.origin + now.pathname, cleared: left.length > 0 };
  } catch {
    return { unsure: true };
  }
}
