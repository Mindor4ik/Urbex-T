import { useEffect, useRef, useState } from 'react';
import { motion } from 'motion/react';

interface SparkParticle {
  x: number;
  y: number;
  vx: number;
  vy: number;
  life: number;
  maxLife: number;
  size: number;
  color: string;
}

interface ElectricArc {
  angle: number;
  length: number;
  jitterSeed: number;
  life: number;
  maxLife: number;
  color: string;
}

const SPARK_COLORS = ['#FFF3B0', '#FFD166', '#FFB703', '#FB8500', '#FF6B00'];

interface SparkSwitchProps {
  checked: boolean;
  onChange: (checked: boolean) => void;
  ariaLabel: string;
  disabled?: boolean;
  className?: string;
}

export function SparkSwitch({
  checked,
  onChange,
  ariaLabel,
  disabled = false,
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
        const timer = window.setTimeout(() => setIsSparking(false), 260);
        return () => window.clearTimeout(timer);
      }

      const canvas = canvasRef.current;
      if (!canvas) {
        const timer = window.setTimeout(() => setIsSparking(false), 450);
        return () => window.clearTimeout(timer);
      }

      const dpr = Math.min(window.devicePixelRatio || 1, 2);
      const width = 104;
      const height = 76;
      canvas.width = width * dpr;
      canvas.height = height * dpr;

      const ctx = canvas.getContext('2d');
      if (!ctx) {
        setIsSparking(false);
        return;
      }

      // Origin centered over the right (ON) thumb position inside the 104x76 bleed canvas
      const originX = width * 0.5 + 10;
      const originY = height * 0.5;

      const particles: SparkParticle[] = Array.from({ length: 14 }, (_, idx) => {
        const angle = (Math.PI * 2 * idx) / 14 + (Math.random() - 0.5) * 0.45;
        const speed = 1.4 + Math.random() * 2.5;
        return {
          x: originX + Math.cos(angle) * 4,
          y: originY + Math.sin(angle) * 4,
          vx: Math.cos(angle) * speed,
          vy: Math.sin(angle) * speed - 0.35,
          life: 0,
          maxLife: 24 + Math.random() * 14,
          size: 1.4 + Math.random() * 1.4,
          color: SPARK_COLORS[idx % SPARK_COLORS.length],
        };
      });

      const arcs: ElectricArc[] = Array.from({ length: 4 }, (_, idx) => ({
        angle: -Math.PI * 0.75 + idx * (Math.PI * 0.5) + (Math.random() - 0.5) * 0.35,
        length: 14 + Math.random() * 10,
        jitterSeed: Math.random() * 100,
        life: 0,
        maxLife: 13 + Math.random() * 6,
        color: idx % 2 === 0 ? '#FFF3B0' : '#FF9F1C',
      }));

      let frame = 0;
      const tick = () => {
        frame += 1;
        ctx.save();
        ctx.scale(dpr, dpr);
        ctx.clearRect(0, 0, width, height);

        // Brief warm core flash at thumb
        if (frame <= 10) {
          const flashAlpha = (1 - frame / 10) * 0.55;
          const grad = ctx.createRadialGradient(originX, originY, 1, originX, originY, 18);
          grad.addColorStop(0, `rgba(255, 243, 176, ${flashAlpha})`);
          grad.addColorStop(0.55, `rgba(255, 166, 0, ${flashAlpha * 0.6})`);
          grad.addColorStop(1, 'rgba(255, 107, 0, 0)');
          ctx.fillStyle = grad;
          ctx.beginPath();
          ctx.arc(originX, originY, 18, 0, Math.PI * 2);
          ctx.fill();
        }

        // Jagged yellow-orange electric arcs
        for (const arc of arcs) {
          arc.life += 1;
          if (arc.life <= arc.maxLife) {
            const alpha = Math.max(0, 1 - arc.life / arc.maxLife);
            ctx.save();
            ctx.globalAlpha = alpha;
            ctx.strokeStyle = arc.color;
            ctx.lineWidth = 1.5;
            ctx.lineCap = 'round';
            ctx.lineJoin = 'round';
            ctx.shadowColor = '#FF8800';
            ctx.shadowBlur = 6;
            ctx.beginPath();
            const startX = originX + Math.cos(arc.angle) * 6;
            const startY = originY + Math.sin(arc.angle) * 6;
            ctx.moveTo(startX, startY);
            const steps = 3;
            for (let s = 1; s <= steps; s++) {
              const t = s / steps;
              const dist = 6 + arc.length * t;
              const perpAngle = arc.angle + Math.PI * 0.5;
              const jitter =
                s < steps
                  ? Math.sin(frame * 1.9 + arc.jitterSeed + s * 2.7) * 4.2
                  : 0;
              const px = originX + Math.cos(arc.angle) * dist + Math.cos(perpAngle) * jitter;
              const py = originY + Math.sin(arc.angle) * dist + Math.sin(perpAngle) * jitter;
              ctx.lineTo(px, py);
            }
            ctx.stroke();
            ctx.restore();
          }
        }

        // Flying glowing sparks with trailing streak
        let anyAlive = frame <= 10;
        for (const p of particles) {
          p.life += 1;
          if (p.life <= p.maxLife) {
            anyAlive = true;
            const prevX = p.x;
            const prevY = p.y;
            p.x += p.vx;
            p.y += p.vy;
            p.vx *= 0.92;
            p.vy = p.vy * 0.92 + 0.045;
            const alpha = Math.max(0, 1 - p.life / p.maxLife);

            ctx.save();
            ctx.globalAlpha = alpha;
            ctx.strokeStyle = p.color;
            ctx.lineWidth = p.size;
            ctx.lineCap = 'round';
            ctx.shadowColor = '#FF8C00';
            ctx.shadowBlur = 5;
            ctx.beginPath();
            ctx.moveTo(prevX, prevY);
            ctx.lineTo(p.x, p.y);
            ctx.stroke();

            ctx.fillStyle = '#FFF8D6';
            ctx.beginPath();
            ctx.arc(p.x, p.y, p.size * 0.55, 0, Math.PI * 2);
            ctx.fill();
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
  }, [checked]);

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
        className={`w-12 h-7 rounded-full border p-0.5 flex items-center transition-colors peer-focus-visible:ring-2 peer-focus-visible:ring-[#5B9D72] ${
          checked
            ? 'bg-[#5B9D72] border-[#6DB386] justify-end'
            : 'bg-[#1A201E] border-[#323E39] justify-start'
        } ${isSparking ? 'ring-2 ring-[#FFB703]/60 shadow-[0_0_12px_rgba(255,166,0,0.45)]' : ''}`}
      >
        <motion.span
          layout
          transition={{ type: 'spring', stiffness: 500, damping: 32 }}
          className={`w-5 h-5 rounded-full shadow ${
            checked ? 'bg-[#0C0F0E]' : 'bg-[#98A49E]'
          }`}
        />
      </span>
      <canvas
        ref={canvasRef}
        aria-hidden="true"
        data-testid="spark-switch-canvas"
        className="pointer-events-none absolute left-1/2 top-1/2 -translate-x-1/2 -translate-y-1/2 w-[104px] h-[76px] z-20"
      />
    </span>
  );
}
