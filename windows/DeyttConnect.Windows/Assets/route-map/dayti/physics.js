export const WIDTH = 96, HEIGHT = 112, FOOT = 98, GRAVITY = 1500;
export const clamp = (value, low, high) => Math.max(low, Math.min(value, Math.max(low, high)));

export function constrain(body, width, height) {
  body.x = clamp(body.x, 8, width - WIDTH - 8);
  body.y = clamp(body.y, 8, height - HEIGHT - 8);
}

export function jumpTo(body, target, duration = 0.95) {
  body.vx = (target.x - body.x) / duration;
  body.vy = (target.y - body.y) / duration - GRAVITY * duration / 2;
  body.support = null;
}

// The same ballistic step drives jumps and throws; only downward crossings land.
export function advance(body, seconds, surfaces, width, height) {
  const dt = clamp(seconds, 0, 1 / 30);
  const oldX = body.x;
  let oldFoot = body.y + FOOT;
  const support = surfaces.find(surface => surface.id === body.support);
  body.x += body.vx * dt;
  const hitWall = body.x < 8 || body.x > width - WIDTH - 8;
  const leaveButton = hitWall && support && support.id !== 'floor';
  if (leaveButton) {
    // Wide buttons can reach beyond the center range available inside the viewport.
    body.y = support.top - FOOT + 1;
    oldFoot = body.y + FOOT;
    body.vx = body.vy = 0;
  } else if (hitWall) body.vx *= -0.25;
  body.x = clamp(body.x, 8, width - WIDTH - 8);
  const center = body.x + WIDTH / 2;
  if (!leaveButton && support && center >= support.left && center <= support.right) {
    body.y = support.top - FOOT;
    body.vy = 0;
    return null;
  }
  body.support = null;
  body.y += body.vy * dt + GRAVITY * dt * dt / 2;
  body.vy += GRAVITY * dt;
  if (body.y < 8) { body.y = 8; body.vy = Math.max(0, body.vy); }
  if (body.vy >= 0) {
    const candidates = surfaces.filter(surface => {
      if (oldFoot > surface.top + 0.5 || body.y + FOOT < surface.top) return false;
      const fraction = clamp((surface.top - oldFoot) / Math.max(0.001, body.y + FOOT - oldFoot), 0, 1);
      const landingCenter = oldX + (body.x - oldX) * fraction + WIDTH / 2;
      return landingCenter >= surface.left && landingCenter <= surface.right;
    }).sort((a, b) => a.top - b.top);
    if (candidates.length) {
      const surface = candidates[0], impact = body.vy;
      body.y = surface.top - FOOT;
      body.vy = 0;
      body.support = surface.id;
      return { surface, impact };
    }
  }
  constrain(body, width, height);
  return null;
}
