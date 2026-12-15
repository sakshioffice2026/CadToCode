(function () {
    "use strict";

    function showError(form, message) {
        var box = form.querySelector("[data-files-error]");
        if (!box) {
            box = document.createElement("div");
            box.className = "cc-alert cc-alert-error";
            box.setAttribute("role", "alert");
            box.setAttribute("data-files-error", "");
            form.appendChild(box);
        }
        box.textContent = message;
        box.hidden = !message;
    }

    function initUpload() {
        var form = document.querySelector("[data-files-upload]");
        if (!form) {
            return;
        }

        var drop = form.querySelector("[data-files-drop]");
        var input = form.querySelector("[data-files-input]");
        var name = form.querySelector("[data-files-name]");
        var submit = form.querySelector("[data-files-submit]");
        var maxBytes = Number(form.getAttribute("data-max-mb")) * 1024 * 1024;

        function refresh() {
            var file = input.files && input.files[0];
            name.hidden = !file;
            name.textContent = file ? file.name : "";

            var tooLarge = !!file && file.size > maxBytes;
            showError(form, tooLarge ? "The file is larger than the allowed size." : "");
            submit.disabled = tooLarge;
        }

        input.addEventListener("change", refresh);

        ["dragenter", "dragover"].forEach(function (type) {
            drop.addEventListener(type, function (event) {
                event.preventDefault();
                drop.classList.add("is-dragging");
            });
        });

        ["dragleave", "drop"].forEach(function (type) {
            drop.addEventListener(type, function (event) {
                event.preventDefault();
                drop.classList.remove("is-dragging");
            });
        });

        drop.addEventListener("drop", function (event) {
            var files = event.dataTransfer && event.dataTransfer.files;
            if (!files || files.length === 0) {
                return;
            }
            if (files.length > 1) {
                showError(form, "Drop one file at a time.");
                return;
            }
            input.files = files;
            refresh();
        });

        form.addEventListener("submit", function () {
            submit.disabled = true;
            submit.textContent = "Uploading...";
        });
    }

    function initConfirm() {
        var form = document.querySelector("[data-files-confirm]");
        if (!form || form.getAttribute("data-image") !== "true") {
            return;
        }

        var image = form.querySelector("[data-files-image]");
        var overlay = form.querySelector("[data-files-overlay]");
        var rows = Array.prototype.slice.call(form.querySelectorAll("[data-files-dimension]"));
        var points = rows.map(function () { return []; });
        var active = -1;
        var ns = "http://www.w3.org/2000/svg";

        function element(tag, attributes) {
            var node = document.createElementNS(ns, tag);
            Object.keys(attributes).forEach(function (key) {
                node.setAttribute(key, attributes[key]);
            });
            return node;
        }

        function draw() {
            overlay.setAttribute("viewBox", "0 0 " + image.naturalWidth + " " + image.naturalHeight);
            while (overlay.firstChild) {
                overlay.removeChild(overlay.firstChild);
            }

            var radius = Math.max(image.naturalWidth, image.naturalHeight) / 200;

            points.forEach(function (pair) {
                pair.forEach(function (p) {
                    overlay.appendChild(element("circle", { cx: p.x, cy: p.y, r: radius }));
                });
                if (pair.length === 2) {
                    overlay.appendChild(element("line", {
                        x1: pair[0].x, y1: pair[0].y, x2: pair[1].x, y2: pair[1].y
                    }));
                }
            });
        }

        rows.forEach(function (row, index) {
            row.querySelector("[data-files-pick]").addEventListener("click", function () {
                active = index;
                points[index] = [];
                row.querySelector("[data-files-pixel-input]").value = "";
                row.querySelector("[data-files-pixels]").textContent = "Click the first point";
                draw();
            });
        });

        overlay.addEventListener("click", function (event) {
            if (active < 0 || !image.naturalWidth) {
                return;
            }

            var box = image.getBoundingClientRect();
            var pair = points[active];
            pair.push({
                x: (event.clientX - box.left) * image.naturalWidth / box.width,
                y: (event.clientY - box.top) * image.naturalHeight / box.height
            });

            var readout = rows[active].querySelector("[data-files-pixels]");

            if (pair.length === 1) {
                readout.textContent = "Click the second point";
            } else {
                var length = Math.hypot(pair[1].x - pair[0].x, pair[1].y - pair[0].y);
                if (length < 1) {
                    points[active] = [];
                    readout.textContent = "Points are too close. Click the first point";
                } else {
                    rows[active].querySelector("[data-files-pixel-input]").value = length.toFixed(4);
                    readout.textContent = length.toFixed(1) + " px";
                    active = -1;
                }
            }

            draw();
        });

        form.addEventListener("submit", function (event) {
            var complete = rows.every(function (row) {
                return Number(row.querySelector("[data-files-pixel-input]").value) > 0
                    && Number(row.querySelector("[data-files-mm]").value) > 0;
            });

            if (!complete) {
                event.preventDefault();
                showError(form, "Pick both pairs of points and enter both lengths in mm.");
            }
        });
    }

    initUpload();
    initConfirm();
})();
