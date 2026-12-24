import { css } from "@umbraco-cms/backoffice/external/lit";

/**
 * The status banner at the top of the Overview and of Sessions: a `uui-box.status` (`ok`, `ready` or `attention`) with a
 * round icon, a headline and one line. It sits beside the view switcher and is as tall as it; the dashboard says how far
 * in and how tall (`--umbrella-banner-inset`, `--umbrella-banner-height`). Findings and notes make it grow downwards.
 */
export const bannerStyles = css`
  .status {
    display: flex;
    flex-direction: column;
    justify-content: center;
    box-sizing: border-box;
    min-height: var(--umbrella-banner-height, auto);
    margin-left: var(--umbrella-banner-inset, 0px);
    border-left: 4px solid var(--uui-color-positive-standalone);
    --uui-box-default-padding: var(--uui-size-space-2) var(--uui-size-space-4);
  }
  .status.ready {
    border-left-color: var(--uui-color-default);
  }
  .status.attention {
    border-left-color: var(--uui-color-warning-standalone);
  }
  .status-head {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: var(--uui-size-space-2) var(--uui-size-space-4);
  }
  .status-icon {
    display: inline-grid;
    place-items: center;
    flex: none;
    width: 2.25rem;
    height: 2.25rem;
    border-radius: 50%;
    font-size: 1.125rem;
    color: var(--uui-color-positive-contrast);
    background: var(--uui-color-positive-standalone);
  }
  /* The default colour is blue in both themes; the interactive one is white in the dark theme. */
  .ready .status-icon {
    color: var(--uui-color-default-contrast);
    background: var(--uui-color-default);
  }
  .attention .status-icon {
    color: var(--uui-color-warning-contrast);
    background: var(--uui-color-warning-standalone);
  }
  .status-text {
    flex: 1 1 14rem;
    min-width: 0;
  }
  .status-text h2,
  .status-text p {
    margin: 0;
    line-height: 1.3;
    overflow: hidden;
  }
  .status-text h2 {
    font-size: var(--uui-type-default-size);
    white-space: nowrap;
    text-overflow: ellipsis;
  }
  /* Two lines at most; the tooltip has the rest. */
  .status-text p {
    display: -webkit-box;
    -webkit-box-orient: vertical;
    -webkit-line-clamp: 2;
    line-clamp: 2;
    color: var(--uui-color-text-alt);
    overflow-wrap: anywhere;
  }
  .status-text strong {
    color: var(--uui-color-text);
  }
  .status-actions {
    display: flex;
    align-items: center;
    flex-wrap: wrap;
    gap: var(--uui-size-space-2);
  }
  .status-actions uui-button {
    --uui-button-height: 30px;
  }
  .sep {
    margin: 0 2px;
    opacity: 0.6;
  }
`;
