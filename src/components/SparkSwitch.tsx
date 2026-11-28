import { useEffect, useRef, useState } from 'react';
import { motion } from 'motion/react';

interface SparkParticle {
  x: number;
  y: number;
  prevX: number;
  prevY: number;
  vx: number;
  vy: number;
  drag: number;
  gravity: number;
  flutterAmp: number;
  flutterFreq: number;
  flutterPhase: number;
  delayFrames: number;
  life: number;
  maxLife: number;
  size: number;
  flickerPhase: number;
}

interface ContactWisp {
  startAngle: number;
  endAngle: number;
  radius: number;
  jitterSeed: number;
  life: number;
  maxLife: number;
}

function emberColor(progress: number): string {
  if (progress < 0.22) return '#FFF9DB';
  if (progress < 0.48) return '#FFD166';
  if (progress < 0.74) return '#FF9F1C';
  return '#F45D01';
}

interface SparkSwitchProps {
  checked: boolean;
  onChange: (checked: boolean) => void;
  ariaLabel: string;
  disabled?: boolean;
  compact?: boolean;
  className?: string;
}

export function SparkSwitch({
  checked,
  onChange,
  ariaLabel,
  disabled = false,
  compact = false,
  className = '',
}: SparkSwitchProps) {
  const prevCheckedRef = useRef(checked);
  const canvasRef = useRef<HTMLCanvasElement | null>(null);
  const rafRef = useRef<number | null>(null);
  const [isSparking, setIsSparking] = useState(false);

  useEffect(() => {
    const wasChecked = prevCheckedRef.current;
    prevCheckedRef.current = checked;

    if (!wasChecked && checked) {
      const prefersReduced =
        typeof window !== 'undefined' &&
        typeof window.matchMedia === 'function' &&
        window.matchMedia('(prefers-reduced-motion: reduce)').matches;

      setIsSparking(true);

      if (prefersReduced) {
        const timer = window.setTimeout(() => setIsSparking(false), 240);
        return () => window.clearTimeout(timer);
      }

      const canvas = canvasRef.current;
      if (!canvas) {
        const timer = window.setTimeout(() => setIsSparking(false), 450);
        return () => window.clearTimeout(timer);
      }

      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      const width = 108;
      const height = 80;
      canvas.width = width * dpr;
      canvas.height = height * dpr;

      const ctx = canvas.getContext('2d');
      if (!ctx) {
        setIsSparking(false);
        return;
      }

      // Origin slightly inside the contact edge of the right (ON) thumb
      const originX = width * 0.5 + (compact ? 9 : 12);
      const originY = height * 0.5;

      // Pick 2 asymmetric jet directions + scattered stray embers so there is never a symmetric star
      const primaryJetAngle = -0.55 + (Math.random() - 0.5) * 0.45;
      const secondaryJetAngle = primaryJetAngle + Math.PI * (0.72 + Math.random() * 0.45);

      const particles: SparkParticle[] = Array.from({ length: 22 }, (_, idx) => {
        const roll = Math.random();
        let angle: number;
        if (roll < 0.48) {
          angle = primaryJetAngle + (Math.random() - 0.5) * 0.95;
        } else if (roll < 0.8) {
          angle = secondaryJetAngle + (Math.random() - 0.5) * 1.05;
        } else {
          angle = Math.random() * Math.PI * 2;
        }

        const isFastEmber = idx % 3 !== 0;
        const speed = isFastEmber
          ? 2.1 + Math.random() * 2.7
          : 0.9 + Math.random() * 1.4;
        const spawnDist = 2 + Math.random() * 4;
        const sx = originX + Math.cos(angle) * spawnDist + (Math.random() - 0.5) * 3;
        const sy = originY + Math.sin(angle) * spawnDist + (Math.random() - 0.5) * 3;

        return {
          x: sx,
          y: sy,
          prevX: sx,
          prevY: sy,
          vx: Math.cos(angle) * speed,
          vy: Math.sin(angle) * speed - 0.45 - Math.random() * 0.45,
          drag: 0.875 + Math.random() * 0.055,
          gravity: 0.095 + Math.random() * 0.075,
          flutterAmp: 0.08 + Math.random() * 0.16,
          flutterFreq: 0.45 + Math.random() * 0.5,
          flutterPhase: Math.random() * Math.PI * 2,
          delayFrames: idx < 12 ? 0 : Math.floor(Math.random() * 5),
          life: 0,
          maxLife: isFastEmber ? 18 + Math.random() * 14 : 24 + Math.random() * 16,
          size: isFastEmber ? 1.15 + Math.random() * 0.9 : 0.95 + Math.random() * 0.8,
          flickerPhase: Math.random() * Math.PI * 2,
        };
      });

      // Tiny short-lived tangential contact wisps hugging the thumb edge (never star rays)
      const wisps: ContactWisp[] = Array.from({ length: 2 }, (_, idx) => {
        const base = (idx === 0 ? primaryJetAngle : secondaryJetAngle) + (Math.random() - 0.5) * 0.5;
        const dir = idx === 0 ? 1 : -1;
        return {
          startAngle: base,
          endAngle: base + dir * (0.45 + Math.random() * 0.4),
          radius: (compact ? 8.5 : 10) + Math.random() * 2.5,
          jitterSeed: Math.random() * 50,
          life: 0,
          maxLife: 7 + Math.random() * 4,
        };
      });

      let frame = 0;
      const tick = () => {
        frame += 1;
        ctx.save();
        ctx.scale(dpr, dpr);
        ctx.clearRect(0, 0, width, height);

        // Pinpoint contact spark core (brief, small, no outer yellow ring)
        if (frame <= 6) {
          const flashAlpha = (1 - frame / 6) * 0.72;
          const cx = originX - 2;
          const cy = originY;
          const grad = ctx.createRadialGradient(cx, cy, 0.5, cx, cy, 9.5);
          grad.addColorStop(0, `rgba(255, 252, 230, ${flashAlpha})`);
          grad.addColorStop(0.55, `rgba(255, 179, 32, ${flashAlpha * 0.52})`);
          grad.addColorStop(1, 'rgba(255, 107, 0, 0)');
          ctx.fillStyle = grad;
          ctx.beginPath();
          ctx.arc(cx, cy, 9.5, 0, Math.PI * 2);
          ctx.fill();
        }

        // Tiny tangential micro-arc wisps right on the contact rim
        for (const w of wisps) {
          w.life += 1;
          if (w.life <= w.maxLife) {
            const alpha = Math.max(0, 1 - w.life / w.maxLife) * 0.85;
            ctx.save();
            ctx.globalAlpha = alpha;
            ctx.strokeStyle = '#FFF3B0';
            ctx.lineWidth = 1.2;
            ctx.lineCap = 'round';
            ctx.lineJoin = 'round';
            ctx.shadowColor = '#FF9F1C';
            ctx.shadowBlur = 4;
            ctx.beginPath();
            const segs = 4;
            for (let s = 0; s <= segs; s++) {
              const frac = s / segs;
              const ang = w.startAngle + (w.endAngle - w.startAngle) * frac;
              const radialJitter =
                s > 0 && s < segs
                  ? Math.sin(frame * 2.1 + w.jitterSeed + s * 3.1) * 2.1
                  : 0;
              const r = w.radius + radialJitter;
              const px = originX + Math.cos(ang) * r;
              const py = originY + Math.sin(ang) * r;
              if (s === 0) ctx.moveTo(px, py);
              else ctx.lineTo(px, py);
            }
            ctx.stroke();
            ctx.restore();
          }
        }

        // Ballistic cooling embers with aerodynamic drag, gravity arc, and micro-flicker
        let anyAlive = frame <= 6;
        for (const p of particles) {
          if (frame <= p.delayFrames) {
            anyAlive = true;
            continue;
          }
          p.life += 1;
          if (p.life <= p.maxLife) {
            anyAlive = true;
            p.prevX = p.x;
            p.prevY = p.y;

            const speedSq = p.vx * p.vx + p.vy * p.vy;
            const speed = Math.sqrt(speedSq) || 0.001;
            const perpX = -p.vy / speed;
            const perpY = p.vx / speed;
            const flutter =
              Math.sin(p.life * p.flutterFreq + p.flutterPhase) * p.flutterAmp;

            p.x += p.vx + perpX * flutter;
            p.y += p.vy + perpY * flutter;
            p.vx *= p.drag;
            p.vy = p.vy * p.drag + p.gravity;

            const progress = p.life / p.maxLife;
            const flicker = 0.72 + 0.28 * Math.sin(p.life * 1.45 + p.flickerPhase);
            const alpha = Math.max(0, (1 - Math.pow(progress, 1.5)) * flicker);
            const color = emberColor(progress);

            ctx.save();
            ctx.globalAlpha = alpha;
            ctx.strokeStyle = color;
            ctx.lineWidth = p.size * (1 - progress * 0.35);
            ctx.lineCap = 'round';
            ctx.shadowColor = '#FF7B00';
            ctx.shadowBlur = 4;
            ctx.beginPath();
            ctx.moveTo(p.prevX, p.prevY);
            ctx.lineTo(p.x, p.y);
            ctx.stroke();

            if (progress < 0.65) {
              ctx.fillStyle = progress < 0.25 ? '#FFFFFF' : '#FFE8A3';
              ctx.beginPath();
              ctx.arc(p.x, p.y, p.size * 0.45, 0, Math.PI * 2);
              ctx.fill();
            }
            ctx.restore();
          }
        }

        ctx.restore();

        if (anyAlive && frame < 44) {
          rafRef.current = window.requestAnimationFrame(tick);
        } else {
          ctx.clearRect(0, 0, canvas.width, canvas.height);
          setIsSparking(false);
          rafRef.current = null;
        }
      };

      rafRef.current = window.requestAnimationFrame(tick);

      return () => {
        if (rafRef.current !== null) {
          window.cancelAnimationFrame(rafRef.current);
          rafRef.current = null;
        }
      };
    } else if (!checked) {
      setIsSparking(false);
    }
  }, [checked, compact]);

  return (
    <span
      className={`relative inline-flex shrink-0 items-center justify-center ${className}`}
      data-sparking={isSparking ? 'true' : 'false'}
    >
      <input
        type="checkbox"
        checked={checked}
        disabled={disabled}
        onChange={(e) => onChange(e.target.checked)}
        aria-label={ariaLabel}
        className="sr-only peer"
      />
      <span
        className={`${compact ? 'w-10 h-6' : 'w-12 h-7'} rounded-full border p-0.5 flex items-center transition-colors peer-focus-visible:ring-2 peer-focus-visible:ring-[#5B9D72] ${
          checked
            ? 'bg-[#5B9D72] border-[#6DB386] justify-end'
            : 'bg-[#1A201E] border-[#323E39] justify-start'
        }`}
      >
        <motion.span
          layout
          transition={{ type: 'spring', stiffness: 500, damping: 32 }}
          className={`${compact ? 'w-4 h-4' : 'w-5 h-5'} rounded-full shadow ${
            checked ? 'bg-[#0C0F0E]' : 'bg-[#98A49E]'
          }`}
        />
      </span>
      <canvas
        ref={canvasRef}
        aria-hidden="true"
        data-testid="spark-switch-canvas"
        className="pointer-events-none absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 w-[108px] h-[80px] z-20"
      />
    </span>
  );
}
