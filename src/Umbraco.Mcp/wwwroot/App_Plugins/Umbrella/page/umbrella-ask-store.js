/**
 * What the chat remembers in this browser: how it looks for good, and what is going on until the tab closes. A browser
 * that keeps nothing, or is full, only makes the chat forget.
 */
const store = (area) => ({
  get(name, otherwise) {
    try {
      return JSON.parse(window[area].getItem(`umbrella-chat.${name}`)) ?? otherwise;
    } catch {
      return otherwise;
    }
  },
  /** Gives false when it could not be kept. */
  set(name, value) {
    try {
      if (value === null) window[area].removeItem(`umbrella-chat.${name}`);
      else window[area].setItem(`umbrella-chat.${name}`, JSON.stringify(value));
      return true;
    } catch {
      return false;
    }
  },
});

export const always = store("localStorage");
export const thisTab = store("sessionStorage");
