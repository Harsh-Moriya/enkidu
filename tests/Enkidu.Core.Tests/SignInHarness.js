// Runs the sign-in script against a stand-in for the browser server's page, for SignInScriptTests. The script's file is
// the argument and what the page is like comes on standard input; what was returned and done goes to standard output.
const fs = require('fs');

const script = eval('(' + fs.readFileSync(process.argv[2], 'utf8') + ')');
const given = JSON.parse(fs.readFileSync(0, 'utf8'));
const after = given.afterEnter || {};

let address = given.address;
const typed = [];
const pressed = [];
const fields = given.fields.map(field => ({ tag: 'INPUT', type: 'text', value: '', frame: 'main', gone: false, ...field }));
const frames = { main: { name: 'main' }, other: { name: 'other' } };
for (const frame of Object.values(frames))
  frame.locator = selector => {
    if (selector !== 'input[type=password]') throw new Error('an unexpected selector: ' + selector);
    return { all: async () => fields.filter(f => f.frame === frame.name && f.type === 'password' && !f.gone).map(handleOf) };
  };

function handleOf(field) {
  const attached = () => { if (field.gone) throw new Error('Element is not attached to the DOM'); };
  return {
    ownerFrame: async () => {
      if (given.movesTo) address = given.movesTo;
      return frames[field.frame];
    },
    getAttribute: async name => (name === 'type' ? field.type : null),
    // As in the browser, an element that has left the page can still be read and written through a handle to it.
    evaluate: async run => {
      return run({
        tagName: field.tag,
        get isConnected() { return !field.gone; },
        get value() { return field.value; },
        set value(v) { if (!field.stuck) field.value = v; },
      });
    },
    fill: async value => {
      attached();
      if (field.hidden) throw new Error('element is not visible');
      if (field.refuses) throw new Error('Element is not an input; it was given ' + value);
      if (value === '' && field.stuck) return;
      field.value = value;
      if (value !== '') typed.push([field.ref, value]);
    },
    press: async key => {
      attached();
      pressed.push([field.ref, key]);
      if (after.address) address = after.address;
      for (const f of fields) {
        if (after.leaves) f.gone = true;
        else if (!after.keeps) f.value = '';
        if (after.hides) f.hidden = true;
        if (after.shows && f.type === 'password') f.type = 'text';
      }
    },
    inputValue: async () => field.value,
  };
}

const page = {
  url: () => address,
  mainFrame: () => frames.main,
  frames: () => Object.values(frames),
  locator: selector => ({
    elementHandle: async () => {
      const field = fields.find(f => 'aria-ref=' + f.ref === selector && !f.gone);
      if (!field) throw new Error('Timeout 2000ms exceeded waiting for ' + selector);
      return handleOf(field);
    },
  }),
  waitForTimeout: async () => {},
  waitForLoadState: async () => { if (given.slow) throw new Error('Timeout 10000ms exceeded.'); },
};

script(page, given.values).then(result => console.log(JSON.stringify({
  result, typed, pressed, left: fields.filter(f => !f.gone && f.value).map(f => f.ref),
  held: fields.filter(f => f.value).map(f => f.ref),
})));
