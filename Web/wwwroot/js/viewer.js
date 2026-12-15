(function () {
    "use strict";

    function initViewer() {
        var root = document.querySelector("[data-viewer]");
        if (!root) {
            return;
        }

        var canvas = root.querySelector("[data-viewer-canvas]");
        var surface = root.querySelector("[data-viewer-surface]");
        var status = root.querySelector("[data-viewer-status]");
        var empty = root.querySelector("[data-viewer-empty]");
        var context = canvas.getContext("2d");

        if (!context) {
            status.textContent = "Canvas rendering is unavailable.";
            return;
        }

        var scene;

        try {
            scene = JSON.parse(root.getAttribute("data-scene") || "{}");
        } catch (error) {
            status.textContent = "The drawing data could not be read.";
            return;
        }

        var primitives = scene.primitives || scene.Primitives || [];
        var bounds = scene.bounds || scene.Bounds || null;

        if (!Array.isArray(primitives) || primitives.length === 0) {
            empty.hidden = false;
            status.textContent = "No geometry";
            return;
        }

        var view = {
            scale: 1,
            offsetX: 0,
            offsetY: 0,
            minScale: 0.000001,
            maxScale: 1000000
        };

        var drag = {
            active: false,
            lastX: 0,
            lastY: 0
        };

        var geometryBounds = calculateBounds(primitives, bounds);

        function value(object, names, fallback) {
            for (var i = 0; i < names.length; i++) {
                if (object && object[names[i]] !== undefined &&
                    object[names[i]] !== null) {
                    return object[names[i]];
                }
            }
            return fallback;
        }

        function point(raw) {
            if (!raw) {
                return null;
            }

            var x = value(raw, ["x", "X"], NaN);
            var y = value(raw, ["y", "Y"], NaN);

            if (!Number.isFinite(Number(x)) ||
                !Number.isFinite(Number(y))) {
                return null;
            }

            return { x: Number(x), y: Number(y) };
        }

        function pointsOf(primitive) {
            var raw = value(
                primitive,
                ["points", "Points", "vertices", "Vertices"],
                []);

            if (!Array.isArray(raw)) {
                return [];
            }

            return raw.map(point).filter(Boolean);
        }

        function primitiveType(primitive) {
            return String(value(
                primitive,
                ["type", "Type", "kind", "Kind"],
                ""
            )).toLowerCase();
        }

        function calculateBounds(items, supplied) {
            var minX = Infinity;
            var minY = Infinity;
            var maxX = -Infinity;
            var maxY = -Infinity;

            function include(p) {
                if (!p) {
                    return;
                }

                minX = Math.min(minX, p.x);
                minY = Math.min(minY, p.y);
                maxX = Math.max(maxX, p.x);
                maxY = Math.max(maxY, p.y);
            }

            if (supplied) {
                var suppliedMin = point(value(
                    supplied,
                    ["min", "Min", "minimum", "Minimum"],
                    null
                ));
                var suppliedMax = point(value(
                    supplied,
                    ["max", "Max", "maximum", "Maximum"],
                    null
                ));

                if (suppliedMin && suppliedMax) {
                    return {
                        minX: suppliedMin.x,
                        minY: suppliedMin.y,
                        maxX: suppliedMax.x,
                        maxY: suppliedMax.y
                    };
                }

                minX = Number(value(supplied, ["minX", "MinX"], NaN));
                minY = Number(value(supplied, ["minY", "MinY"], NaN));
                maxX = Number(value(supplied, ["maxX", "MaxX"], NaN));
                maxY = Number(value(supplied, ["maxY", "MaxY"], NaN));

                if ([minX, minY, maxX, maxY].every(Number.isFinite)) {
                    return { minX: minX, minY: minY, maxX: maxX, maxY: maxY };
                }
            }

            items.forEach(function (item) {
                pointsOf(item).forEach(include);

                var center = point(value(item, ["center", "Center"], null));
                var radius = Number(value(item, ["radius", "Radius"], 0));

                if (center && Number.isFinite(radius)) {
                    include({ x: center.x - radius, y: center.y - radius });
                    include({ x: center.x + radius, y: center.y + radius });
                }

                include(point(value(item, ["start", "Start"], null)));
                include(point(value(item, ["end", "End"], null)));
                include(point(value(item, ["position", "Position"], null)));
            });

            if (![minX, minY, maxX, maxY].every(Number.isFinite)) {
                return { minX: -1, minY: -1, maxX: 1, maxY: 1 };
            }

            if (maxX - minX < 0.000001) {
                minX -= 1;
                maxX += 1;
            }

            if (maxY - minY < 0.000001) {
                minY -= 1;
                maxY += 1;
            }

            return { minX: minX, minY: minY, maxX: maxX, maxY: maxY };
        }

        function resize() {
            var rect = surface.getBoundingClientRect();
            var ratio = window.devicePixelRatio || 1;

            canvas.width = Math.max(1, Math.round(rect.width * ratio));
            canvas.height = Math.max(1, Math.round(rect.height * ratio));

            canvas.style.width = rect.width + "px";
            canvas.style.height = rect.height + "px";

            context.setTransform(ratio, 0, 0, ratio, 0, 0);
            render();
        }

        function worldToScreen(p) {
            var rect = surface.getBoundingClientRect();

            return {
                x: rect.width / 2 + view.offsetX +
                    (p.x - (geometryBounds.minX + geometryBounds.maxX) / 2) * view.scale,
                y: rect.height / 2 + view.offsetY -
                    (p.y - (geometryBounds.minY + geometryBounds.maxY) / 2) * view.scale
            };
        }

        function drawLine(start, end) {
            if (!start || !end) {
                return;
            }

            var a = worldToScreen(start);
            var b = worldToScreen(end);

            context.beginPath();
            context.moveTo(a.x, a.y);
            context.lineTo(b.x, b.y);
            context.stroke();
        }

        function drawPolyline(points, closed) {
            if (points.length < 2) {
                return;
            }

            var first = worldToScreen(points[0]);

            context.beginPath();
            context.moveTo(first.x, first.y);

            for (var i = 1; i < points.length; i++) {
                var p = worldToScreen(points[i]);
                context.lineTo(p.x, p.y);
            }

            if (closed) {
                context.closePath();
            }

            context.stroke();
        }

        function drawCircle(center, radius) {
            if (!center || !Number.isFinite(radius) || radius <= 0) {
                return;
            }

            var p = worldToScreen(center);

            context.beginPath();
            context.arc(p.x, p.y, radius * view.scale, 0, Math.PI * 2);
            context.stroke();
        }

        function drawArc(primitive) {
            var center = point(value(primitive, ["center", "Center"], null));
            var radius = Number(value(primitive, ["radius", "Radius"], NaN));
            var startAngle = Number(value(
                primitive,
                ["startAngle", "StartAngle"],
                0
            ));
            var sweepAngle = Number(value(
                primitive,
                ["sweepAngle", "SweepAngle"],
                0
            ));

            if (!center || !Number.isFinite(radius) ||
                !Number.isFinite(startAngle) ||
                !Number.isFinite(sweepAngle)) {
                drawPolyline(pointsOf(primitive), false);
                return;
            }

            var steps = Math.max(
                8,
                Math.min(256, Math.ceil(Math.abs(sweepAngle) / (Math.PI / 36)))
            );

            var sampled = [];

            for (var i = 0; i <= steps; i++) {
                var angle = startAngle + sweepAngle * i / steps;
                sampled.push({
                    x: center.x + Math.cos(angle) * radius,
                    y: center.y + Math.sin(angle) * radius
                });
            }

            drawPolyline(sampled, false);
        }

        function drawText(primitive) {
            var position = point(value(
                primitive,
                ["position", "Position", "start", "Start"],
                null
            ));

            var content = String(value(
                primitive,
                ["text", "Text", "value", "Value"],
                ""
            ));

            if (!position || !content) {
                return;
            }

            var p = worldToScreen(position);

            context.save();
            context.fillStyle = "#cbd5e1";
            context.font = "12px monospace";
            context.fillText(content, p.x, p.y);
            context.restore();
        }

        function drawPrimitive(primitive) {
            var type = primitiveType(primitive);
            var points = pointsOf(primitive);

            context.strokeStyle = "#38bdf8";
            context.lineWidth = 1.35;
            context.lineJoin = "round";
            context.lineCap = "round";

            if (type.indexOf("line") >= 0) {
                var start = point(value(primitive, ["start", "Start"], null));
                var end = point(value(primitive, ["end", "End"], null));

                if (start && end) {
                    drawLine(start, end);
                } else {
                    drawPolyline(points, false);
                }
            } else if (type.indexOf("circle") >= 0) {
                drawCircle(
                    point(value(primitive, ["center", "Center"], null)),
                    Number(value(primitive, ["radius", "Radius"], NaN))
                );
            } else if (type.indexOf("arc") >= 0) {
                drawArc(primitive);
            } else if (type.indexOf("text") >= 0) {
                drawText(primitive);
            } else if (type.indexOf("polyline") >= 0 ||
                type.indexOf("polygon") >= 0) {
                drawPolyline(
                    points,
                    Boolean(value(primitive, ["closed", "Closed"], false))
                );
            } else if (points.length > 0) {
                drawPolyline(
                    points,
                    Boolean(value(primitive, ["closed", "Closed"], false))
                );
            }
        }

        function drawGrid(width, height) {
            var spacing = 40;

            context.save();
            context.strokeStyle = "rgba(148, 163, 184, 0.08)";
            context.lineWidth = 1;
            context.beginPath();

            for (var x = 0; x <= width; x += spacing) {
                context.moveTo(x, 0);
                context.lineTo(x, height);
            }

            for (var y = 0; y <= height; y += spacing) {
                context.moveTo(0, y);
                context.lineTo(width, y);
            }

            context.stroke();
            context.restore();
        }

        function render() {
            var rect = surface.getBoundingClientRect();

            context.clearRect(0, 0, rect.width, rect.height);
            context.fillStyle = "#0a0e18";
            context.fillRect(0, 0, rect.width, rect.height);

            drawGrid(rect.width, rect.height);

            primitives.forEach(drawPrimitive);

            status.textContent =
                primitives.length.toLocaleString() + " drawing elements";
        }

        function fit() {
            var rect = surface.getBoundingClientRect();
            var width = Math.max(1, geometryBounds.maxX - geometryBounds.minX);
            var height = Math.max(1, geometryBounds.maxY - geometryBounds.minY);
            var padding = 48;

            view.scale = Math.min(
                (rect.width - padding * 2) / width,
                (rect.height - padding * 2) / height
            );

            view.scale = Math.max(
                view.minScale,
                Math.min(view.maxScale, view.scale)
            );

            view.offsetX = 0;
            view.offsetY = 0;
            render();
        }

        function zoom(factor, anchorX, anchorY) {
            var rect = surface.getBoundingClientRect();
            var x = anchorX === undefined ? rect.width / 2 : anchorX;
            var y = anchorY === undefined ? rect.height / 2 : anchorY;

            var oldScale = view.scale;
            var nextScale = Math.max(
                view.minScale,
                Math.min(view.maxScale, oldScale * factor)
            );

            var actualFactor = nextScale / oldScale;

            view.offsetX = x - (x - view.offsetX) * actualFactor;
            view.offsetY = y - (y - view.offsetY) * actualFactor;
            view.scale = nextScale;

            render();
        }

        root.querySelectorAll("[data-viewer-action]").forEach(function (button) {
            button.addEventListener("click", function () {
                var action = button.getAttribute("data-viewer-action");

                if (action === "fit") {
                    fit();
                } else if (action === "zoom-in") {
                    zoom(1.25);
                } else if (action === "zoom-out") {
                    zoom(0.8);
                } else if (action === "reset") {
                    fit();
                }
            });
        });

        surface.addEventListener("wheel", function (event) {
            event.preventDefault();

            var rect = surface.getBoundingClientRect();
            zoom(
                event.deltaY < 0 ? 1.12 : 0.89,
                event.clientX - rect.left,
                event.clientY - rect.top
            );
        }, { passive: false });

        surface.addEventListener("pointerdown", function (event) {
            if (event.button !== 0) {
                return;
            }

            drag.active = true;
            drag.lastX = event.clientX;
            drag.lastY = event.clientY;

            surface.setPointerCapture(event.pointerId);
            surface.classList.add("is-panning");
        });

        surface.addEventListener("pointermove", function (event) {
            if (!drag.active) {
                return;
            }

            view.offsetX += event.clientX - drag.lastX;
            view.offsetY += event.clientY - drag.lastY;

            drag.lastX = event.clientX;
            drag.lastY = event.clientY;

            render();
        });

        function stopDragging() {
            drag.active = false;
            surface.classList.remove("is-panning");
        }

        surface.addEventListener("pointerup", stopDragging);
        surface.addEventListener("pointercancel", stopDragging);
        surface.addEventListener("lostpointercapture", stopDragging);

        if (typeof ResizeObserver !== "undefined") {
            new ResizeObserver(resize).observe(surface);
        } else {
            window.addEventListener("resize", resize);
        }

        resize();
        fit();
    }

    document.addEventListener("DOMContentLoaded", initViewer);
})();