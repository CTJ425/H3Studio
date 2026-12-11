/** Quick settings for the Generate page, tested on a 12 GB Arc B580 (see docs/report/2026-12-10). LoRAs are replaced, not appended. */
const H3SB_TURBO = 'minimax_h3_fl2v_turbo_4step_v1.0_768p_comfyui_bf16';
const H3SB_QWEN_SAKURA = 'Sakura-MiniMax-H3-TextEncoder-Uncensored-Q4_K_M-14.05GiB.gguf';
const H3SB_VIDEO_BASE = { vae: 'minimax_h3_video_vae_fp16', steps: 4, cfgscale: 1, sampler: 'res_multistep', scheduler: 'simple', aspectratio: 'Custom', width: 640, height: 352, videofps: 24 };
const H3SB_QUICK = [
    { label: '一般', title: 'pruned Q4＋Turbo，640×352：預設，最穩；Qwen：Sakura 未審查版', params: Object.assign({}, H3SB_VIDEO_BASE, { model: 'minimax_h3_fl2va_pruned-Q4_K.gguf', loras: H3SB_TURBO, loraweights: '1', qwenmodel: H3SB_QWEN_SAKURA }) },
    { label: '未審查', title: 'Sulphur-3 Q4＋Turbo，640×352；Qwen：Sakura 未審查版', params: Object.assign({}, H3SB_VIDEO_BASE, { model: 'Sulphur-3-Q4_K_M.gguf', loras: H3SB_TURBO, loraweights: '1', qwenmodel: H3SB_QWEN_SAKURA }) },
    { label: 'H3＋Mystic', title: 'pruned Q4＋Turbo＋MysticXXX V5（0.8），640×352；Qwen：Sakura 未審查版', params: Object.assign({}, H3SB_VIDEO_BASE, { model: 'minimax_h3_fl2va_pruned-Q4_K.gguf', loras: `${H3SB_TURBO},MysticXXX_MMH3-V5`, loraweights: '1,0.8', qwenmodel: H3SB_QWEN_SAKURA }) },
    { label: '未審查＋Mystic', title: 'Sulphur-3 Q4＋Turbo＋MysticXXX V5（0.8），640×352；Qwen：Sakura 未審查版', params: Object.assign({}, H3SB_VIDEO_BASE, { model: 'Sulphur-3-Q4_K_M.gguf', loras: `${H3SB_TURBO},MysticXXX_MMH3-V5`, loraweights: '1,0.8', qwenmodel: H3SB_QWEN_SAKURA }) },
    { label: '精修 960', title: '只把解析度改成 960×544（每鏡約 2.9 倍時間，臉部與路人較乾淨）', params: { aspectratio: 'Custom', width: 960, height: 544 } },
    { label: '預覽 640', title: '只把解析度改回 640×352', params: { aspectratio: 'Custom', width: 640, height: 352 } }
];

/** H3 Studio storyboard tab: write storyboards with the local LLM (StoryboardPlanner), edit/import/export them,
 * draw keyframes with H3-Image (KeyframeGenerator), and run them as server-side jobs (StoryboardRunner). */
class H3StoryboardTab {
    constructor() {
        this.el = id => getRequiredElementById(id);
        this.board = { title: '', character: '', style: '', audio: '', start_frame: '', reference: null, keyframes: [null], shots: [] };
        this.selectedJob = null;
        this.planId = null;
        this.kfJob = null;
        this.renderQuick();
        this.ensureResPicker();
        this.el('h3sb_kf_mode').addEventListener('change', () => this.updateMode());
        this.el('h3sb_ref_upload').addEventListener('click', () => this.el('h3sb_ref_file').click());
        this.el('h3sb_ref_file').addEventListener('change', () => this.uploadReference());
        this.el('h3sb_ref_make').addEventListener('click', () => this.startKeyframes([], true));
        this.el('h3sb_ref_clear').addEventListener('click', () => { this.board.reference = null; this.renderKeyframes(); });
        this.el('h3sb_kf_missing').addEventListener('click', () => this.startKeyframes(null, false));
        this.el('h3sb_kf_all').addEventListener('click', () => {
            if (confirm('全部影格重畫？已經畫好的會被取代。')) {
                this.startKeyframes(this.board.shots.map((_, i) => i).concat([this.board.shots.length]), false);
            }
        });
        this.el('h3sb_kf_cancel').addEventListener('click', () => genericRequest('H3StudioKeyframesCancel', { job_id: this.kfJob }, () => {}));
        this.el('h3sb_plan').addEventListener('click', () => this.startPlan());
        this.el('h3sb_plan_cancel').addEventListener('click', () => genericRequest('H3StudioPlanCancel', { plan_id: this.planId }, () => {}));
        this.el('h3sb_import_file').addEventListener('click', () => this.el('h3sb_file').click());
        this.el('h3sb_file').addEventListener('change', () => this.importFile());
        this.el('h3sb_import_paste').addEventListener('click', () => {
            let box = this.el('h3sb_paste_box');
            box.style.display = box.style.display == 'none' ? '' : 'none';
        });
        this.el('h3sb_paste_apply').addEventListener('click', () => {
            this.importText(this.el('h3sb_paste').value, this.el('h3sb_paste_append').checked);
            this.el('h3sb_paste_box').style.display = 'none';
        });
        this.el('h3sb_export').addEventListener('click', () => this.exportJson());
        this.el('h3sb_save').addEventListener('click', () => this.save());
        this.el('h3sb_load').addEventListener('click', () => this.load());
        this.el('h3sb_add').addEventListener('click', () => {
            this.readMeta();
            this.board.shots.push({ seconds: 6, chain: true, scene_zh: '', action: '', camera: '', end_frame: '' });
            this.renderRows();
        });
        this.el('h3sb_preview').addEventListener('click', () => this.preview());
        this.el('h3sb_run').addEventListener('click', () => this.startJob());
        this.renderRows();
        this.updateMode();
        sessionReadyCallbacks.push(() => {
            this.loadModels();
            this.loadSavedList();
            this.refresh();
            setInterval(() => this.refresh(), 10000);
        });
    }

    setStatus(id, text) {
        this.el(id).innerText = text;
    }

    // ---------- ① LLM planning ----------

    loadModels() {
        genericRequest('H3StudioLlmModels', {}, data => {
            let select = this.el('h3sb_model');
            select.innerHTML = '';
            if (data.error) {
                this.setStatus('h3sb_plan_status', data.error);
                return;
            }
            for (let model of data.models) {
                let option = document.createElement('option');
                option.value = model;
                option.innerText = model;
                option.selected = model == data.default;
                select.appendChild(option);
            }
        }, 0, e => this.setStatus('h3sb_plan_status', `${e}`));
    }

    startPlan() {
        let topic = this.el('h3sb_topic').value.trim();
        let outline = this.el('h3sb_outline').value.trim();
        if (!topic && !outline) {
            this.setStatus('h3sb_plan_status', '請先輸入主題或大綱。');
            return;
        }
        this.readMeta();
        let body = {
            topic: topic,
            total_seconds: parseInt(this.el('h3sb_total').value) || 60,
            shot_min: parseInt(this.el('h3sb_min').value) || 4,
            shot_max: parseInt(this.el('h3sb_max').value) || 8,
            model: this.el('h3sb_model').value,
            outline: outline,
            character: this.board.character.trim(),
            style: this.board.style.trim(),
            audio: this.board.audio.trim()
        };
        this.planReference = this.board.reference;
        this.el('h3sb_plan').disabled = true;
        genericRequest('H3StudioPlanStart', body, data => {
            if (data.error) {
                this.el('h3sb_plan').disabled = false;
                this.setStatus('h3sb_plan_status', data.error);
                return;
            }
            this.planId = data.plan_id;
            this.el('h3sb_plan_cancel').style.display = '';
            this.setStatus('h3sb_plan_status', '開始寫分鏡（第一次載入模型需要約 1 分鐘）…');
            this.pollPlan();
        }, 0, e => {
            this.el('h3sb_plan').disabled = false;
            this.setStatus('h3sb_plan_status', `${e}`);
        });
    }

    pollPlan() {
        genericRequest('H3StudioPlanStatus', { plan_id: this.planId }, data => {
            let plan = data.plan;
            if (!plan) {
                return;
            }
            let last = plan.Log.length ? plan.Log[plan.Log.length - 1] : '';
            this.setStatus('h3sb_plan_status', `${plan.Step}/${plan.Steps || '?'} ｜ ${last}`);
            if (plan.State == 'running') {
                setTimeout(() => this.pollPlan(), 3000);
                return;
            }
            this.el('h3sb_plan').disabled = false;
            this.el('h3sb_plan_cancel').style.display = 'none';
            if (plan.State == 'done') {
                // Keep the character reference image the user prepared: the new storyboard keeps (or translates) their character.
                if (this.planReference && !plan.Storyboard.reference) {
                    plan.Storyboard.reference = this.planReference;
                }
                this.setBoard(plan.Storyboard);
                this.loadSavedList();
                this.setStatus('h3sb_plan_status', `完成：${plan.Storyboard.shots.length} 鏡，已存成「${plan.SavedAs}」。`);
            }
        }, 0, e => {
            // Plans live in server memory: after a SwarmUI restart the ID is gone for good, so stop instead of polling forever.
            if (`${e}`.includes('No such plan')) {
                this.el('h3sb_plan').disabled = false;
                this.el('h3sb_plan_cancel').style.display = 'none';
                this.setStatus('h3sb_plan_status', '寫分鏡已中斷（SwarmUI 重啟過），請再按一次「寫分鏡」。');
                return;
            }
            setTimeout(() => this.pollPlan(), 5000);
        });
    }

    // ---------- ② storyboard table ----------

    setBoard(board) {
        this.board = Object.assign({}, board, {
            title: board.title || '', character: board.character || '', style: board.style || '', audio: board.audio || '',
            start_frame: board.start_frame || '', reference: board.reference || null,
            shots: (board.shots || []).map(s => typeof s == 'string' ? { seconds: 8, chain: true, prompt: s } : Object.assign({ seconds: 8, chain: true }, s))
        });
        this.board.keyframes = (board.keyframes || []).slice(0, this.board.shots.length + 1);
        this.fitKeyframes();
        this.el('h3sb_title').value = this.board.title;
        this.el('h3sb_character').value = this.board.character;
        this.el('h3sb_style').value = this.board.style;
        this.el('h3sb_audio').value = this.board.audio;
        this.el('h3sb_start_frame').value = this.board.start_frame;
        this.el('h3sb_prompts').style.display = 'none';
        if (this.board.keyframes.some(k => k) || this.board.reference) {
            this.el('h3sb_kf_mode').checked = true;
        }
        this.updateMode();
        this.renderRows();
    }

    readMeta() {
        this.board.title = this.el('h3sb_title').value;
        this.board.character = this.el('h3sb_character').value;
        this.board.style = this.el('h3sb_style').value;
        this.board.audio = this.el('h3sb_audio').value;
        this.board.start_frame = this.el('h3sb_start_frame').value;
        this.fitKeyframes();
        return this.board;
    }

    /** keyframes always has shots + 1 entries (null = not drawn yet). */
    fitKeyframes() {
        let frames = this.board.keyframes || [];
        while (frames.length < this.board.shots.length + 1) {
            frames.push(null);
        }
        frames.length = this.board.shots.length + 1;
        this.board.keyframes = frames;
    }

    /** Plain-text shots (imported prompts) keep their text in 'prompt'; LLM shots use 'action'. */
    textField(shot) {
        return shot.prompt && !shot.action ? 'prompt' : 'action';
    }

    renderRows() {
        this.fitKeyframes();
        let body = this.el('h3sb_rows');
        body.innerHTML = '';
        this.board.shots.forEach((shot, i) => {
            let row = document.createElement('tr');
            let cell = child => {
                let td = document.createElement('td');
                td.appendChild(child);
                row.appendChild(td);
                return td;
            };
            cell(document.createTextNode(`${i + 1}`));
            let seconds = document.createElement('input');
            seconds.type = 'number';
            seconds.min = 2;
            seconds.max = 15;
            seconds.className = 'h3sb-num';
            seconds.value = shot.seconds;
            seconds.addEventListener('change', () => { shot.seconds = parseInt(seconds.value) || 6; this.updateTotal(); });
            cell(seconds);
            let chain = document.createElement('input');
            chain.type = 'checkbox';
            chain.checked = shot.chain !== false;
            chain.addEventListener('change', () => shot.chain = chain.checked);
            cell(chain);
            let field = this.textField(shot);
            for (let [key, rows] of [['scene_zh', 2], [field, 3], ['camera', 2], ['end_frame', 3]]) {
                let area = document.createElement('textarea');
                area.rows = rows;
                area.value = shot[key] || '';
                area.addEventListener('change', () => shot[key] = area.value);
                let td = cell(area);
                td.className = `h3sb-cell-${key == 'prompt' ? 'action' : key}`;
                if (key == 'end_frame') {
                    area.placeholder = '最後一格的靜止畫面（英文）';
                    td.classList.add('h3sb-kf-only');
                }
            }
            cell(this.frameThumb(i + 1)).classList.add('h3sb-kf-only');
            let tools = document.createElement('div');
            let rewrite = document.createElement('button');
            rewrite.className = 'basic-button';
            rewrite.innerText = '重寫';
            rewrite.title = '用 LLM 重寫這一鏡';
            rewrite.addEventListener('click', () => this.rewrite(i, rewrite));
            let remove = document.createElement('button');
            remove.className = 'basic-button';
            remove.innerText = '刪除';
            remove.addEventListener('click', () => {
                this.readMeta();
                this.board.shots.splice(i, 1);
                this.board.keyframes.splice(i + 1, 1);
                this.renderRows();
            });
            tools.appendChild(rewrite);
            tools.appendChild(remove);
            cell(tools);
            body.appendChild(row);
        });
        this.updateTotal();
        this.renderKeyframes();
    }

    updateTotal() {
        let total = this.board.shots.reduce((sum, s) => sum + (parseInt(s.seconds) || 0), 0);
        this.setStatus('h3sb_board_status', `${this.board.shots.length} 鏡，約 ${Math.floor(total / 60)} 分 ${total % 60} 秒`);
    }

    rewrite(index, button) {
        let hint = window.prompt('重寫這一鏡的要求（可留空，例如：改成近景、她停下來買咖啡）', '');
        if (hint === null) {
            return;
        }
        button.disabled = true;
        button.innerText = '重寫中…';
        genericRequest('H3StudioRewriteShot', { storyboard: this.readMeta(), index: index, hint: hint, model: this.el('h3sb_model').value }, data => {
            button.disabled = false;
            button.innerText = '重寫';
            if (data.error) {
                showError(data.error);
                return;
            }
            this.board.shots[index] = data.shot;
            this.renderRows();
        }, 0, e => {
            button.disabled = false;
            button.innerText = '重寫';
            showError(e);
        });
    }

    preview() {
        genericRequest('H3StudioComposePrompts', { storyboard: this.readMeta() }, data => {
            let box = this.el('h3sb_prompts');
            box.innerText = (data.prompts || []).map((p, i) => `#${i + 1} (${this.board.shots[i].seconds}s${this.board.shots[i].chain === false ? '，不接力' : ''})\n${p}`).join('\n\n');
            box.style.display = '';
        });
    }

    // ---------- import / export / save ----------

    /** Accepts a storyboard JSON, a JSON array of prompts, CSV (seconds,chain,prompt) or plain text (one shot per line, optional "8s |" prefix). */
    importText(text, append) {
        let defaultSeconds = parseInt(this.el('h3sb_default_seconds').value) || 8;
        let board = null;
        let trimmed = text.trim();
        if (trimmed.startsWith('{') || trimmed.startsWith('[')) {
            try {
                let data = JSON.parse(trimmed);
                board = Array.isArray(data) ? { shots: data } : data;
                board.shots = (board.shots || []).map(s => typeof s == 'string' ? { seconds: defaultSeconds, chain: true, prompt: s } : s);
            }
            catch (e) {
                showError(`JSON 格式錯誤：${e}`);
                return;
            }
        }
        else {
            let shots = [];
            for (let line of trimmed.split('\n').map(l => l.trim()).filter(l => l.length > 0)) {
                let csv = line.match(/^(\d+(?:\.\d+)?)\s*,\s*(true|false|1|0|yes|no|y|n|是|否)?\s*,\s*(.+)$/i);
                if (csv) {
                    shots.push({ seconds: Math.round(parseFloat(csv[1])), chain: !/^(false|0|no|n|否)$/i.test(csv[2] || ''), prompt: csv[3].replace(/^"|"$/g, '') });
                    continue;
                }
                if (/^seconds\s*,/i.test(line) || /^秒/.test(line)) {
                    continue; // CSV header
                }
                let timed = line.match(/^(\d+(?:\.\d+)?)\s*(?:s|秒)\s*[|:：｜]\s*(.+)$/i);
                shots.push(timed ? { seconds: Math.round(parseFloat(timed[1])), chain: true, prompt: timed[2] } : { seconds: defaultSeconds, chain: true, prompt: line });
            }
            board = { shots: shots };
        }
        if (append) {
            this.readMeta();
            this.board.shots = this.board.shots.concat(board.shots);
            this.renderRows();
        }
        else {
            this.setBoard(Object.assign({ title: '', character: '', style: '', audio: '' }, board));
        }
    }

    importFile() {
        let file = this.el('h3sb_file').files[0];
        if (!file) {
            return;
        }
        let reader = new FileReader();
        reader.onload = () => {
            this.importText(reader.result, false);
            if (!this.board.title) {
                this.el('h3sb_title').value = file.name.replace(/\.[^.]+$/, '');
            }
        };
        reader.readAsText(file);
        this.el('h3sb_file').value = '';
    }

    exportJson() {
        let board = this.readMeta();
        let blob = new Blob([JSON.stringify(board, null, 1)], { type: 'application/json' });
        let link = document.createElement('a');
        link.href = URL.createObjectURL(blob);
        link.download = `${(board.title || 'storyboard').replace(/[\\/:*?"<>|]+/g, '_')}.json`;
        link.click();
        setTimeout(() => URL.revokeObjectURL(link.href), 5000);
    }

    save() {
        genericRequest('H3StudioSaveStoryboard', { storyboard: this.readMeta() }, data => {
            this.setStatus('h3sb_board_status', `已存成「${data.name}」`);
            this.loadSavedList();
        });
    }

    loadSavedList() {
        genericRequest('H3StudioListStoryboards', {}, data => {
            let select = this.el('h3sb_saved');
            select.innerHTML = '';
            for (let item of data.storyboards || []) {
                let option = document.createElement('option');
                option.value = item.name;
                option.innerText = `${item.name}（${item.modified}）`;
                select.appendChild(option);
            }
        }, 0, () => {});
    }

    load() {
        let name = this.el('h3sb_saved').value;
        if (!name) {
            return;
        }
        genericRequest('H3StudioListStoryboards', { name: name }, data => {
            if (data.storyboard) {
                this.setBoard(data.storyboard);
            }
        });
    }

    /** The ③ resolution picker (also built here, so it shows before SwarmUI reloads the tab HTML). */
    ensureResPicker() {
        if (document.getElementById('h3sb_res')) {
            return;
        }
        let label = document.createElement('label');
        label.title = '直接決定影片解析度，不受 Generate 頁的比例／邊長影響';
        label.append('解析度 ');
        let select = document.createElement('select');
        select.id = 'h3sb_res';
        for (let [value, text] of [['640x352', '640×352（預設，最穩）'], ['960x544', '960×544（精修，每鏡約 2.9 倍時間）'], ['', '跟隨 Generate 頁']]) {
            select.appendChild(new Option(text, value, value == '640x352', value == '640x352'));
        }
        label.appendChild(select);
        let run = this.el('h3sb_run');
        run.parentElement.insertBefore(label, run);
    }

    // ---------- quick settings ----------

    renderQuick() {
        let box = this.el('h3sb_quick_buttons');
        for (let quick of H3SB_QUICK) {
            let button = document.createElement('button');
            button.className = 'basic-button';
            button.innerText = quick.label;
            button.title = quick.title;
            button.addEventListener('click', () => this.applyQuick(quick));
            box.appendChild(button);
        }
    }

    /** Sets Generate-page parameters directly (like a SwarmUI preset, but LoRAs replace the current list instead of being appended). */
    applyQuick(quick) {
        let missing = [];
        for (let [key, value] of Object.entries(quick.params)) {
            let param = gen_param_types.find(p => p.id == key);
            if (!param) {
                missing.push(key);
                continue;
            }
            setDirectParamValue(param, value);
            if (param.group && param.group.toggles) {
                let toggler = document.getElementById(`input_group_content_${param.group.id}_toggle`);
                if (toggler) {
                    toggler.checked = true;
                    doToggleGroup(`input_group_content_${param.group.id}`);
                }
            }
        }
        this.setStatus('h3sb_quick_status', `已套用「${quick.label}」：${quick.title}${missing.length ? `（找不到參數：${missing.join(', ')}）` : ''}`);
    }

    // ---------- keyframe mode ----------

    keyframeMode() {
        return this.el('h3sb_kf_mode').checked;
    }

    updateMode() {
        let on = this.keyframeMode();
        document.querySelector('.h3sb-wrap').classList.toggle('h3sb-kf-on', on);
        this.el('h3sb_chain').disabled = on;
        this.setStatus('h3sb_run_mode', on ? '關鍵影格模式：每鏡從第 i 張影格補間到第 i+1 張（接力設定不使用）' : '');
    }

    /** A thumbnail cell for keyframe i (0 = opening frame) with a redraw button. */
    frameThumb(index) {
        let box = document.createElement('div');
        box.className = 'h3sb-kf-cell';
        box.dataset.kf = index;
        return box;
    }

    renderKeyframes() {
        this.fitKeyframes();
        let fill = (box, index) => {
            box.innerHTML = '';
            let url = this.board.keyframes[index];
            let busy = this.kfBusy && this.kfBusy.includes(index);
            if (url) {
                let link = document.createElement('a');
                link.href = url;
                link.target = '_blank';
                let img = document.createElement('img');
                img.src = url;
                img.className = 'h3sb-thumb';
                img.title = `影格 #${index}（點開看大圖）`;
                link.appendChild(img);
                box.appendChild(link);
            }
            else {
                box.appendChild(createDiv(null, 'h3sb-thumb h3sb-thumb-empty', busy ? '繪製中…' : '尚未畫'));
            }
            let redraw = document.createElement('button');
            redraw.className = 'basic-button';
            redraw.innerText = url ? '重畫' : '畫';
            redraw.disabled = !!this.kfJob;
            redraw.addEventListener('click', () => this.startKeyframes([index], false));
            box.appendChild(redraw);
        };
        let first = this.el('h3sb_kf0');
        first.classList.add('h3sb-kf-cell');
        fill(first, 0);
        for (let box of this.el('h3sb_rows').querySelectorAll('.h3sb-kf-cell')) {
            fill(box, parseInt(box.dataset.kf));
        }
        let ref = this.el('h3sb_ref_thumb');
        ref.innerHTML = '';
        if (this.board.reference) {
            let img = document.createElement('img');
            img.src = this.board.reference;
            img.className = 'h3sb-thumb';
            img.title = '角色參考圖：每張影格都以它為準';
            ref.appendChild(img);
            ref.classList.remove('h3sb-thumb-empty');
        }
        else {
            ref.innerText = '沒有參考圖';
            ref.classList.add('h3sb-thumb-empty');
        }
        let drawn = this.board.keyframes.filter(k => k).length;
        if (!this.kfJob) {
            this.setStatus('h3sb_kf_status', `影格 ${drawn}/${this.board.keyframes.length}${this.board.reference ? '' : '（建議先準備參考圖）'}`);
        }
        for (let id of ['h3sb_kf_missing', 'h3sb_kf_all', 'h3sb_ref_make', 'h3sb_ref_upload']) {
            this.el(id).disabled = !!this.kfJob;
        }
    }

    /** Uploaded references are scaled to 640 px wide in the browser: that is all H3-Image uses, and it keeps saved storyboards small. */
    uploadReference() {
        let file = this.el('h3sb_ref_file').files[0];
        this.el('h3sb_ref_file').value = '';
        if (!file) {
            return;
        }
        let reader = new FileReader();
        reader.onload = () => {
            let img = new Image();
            img.onload = () => {
                let scale = Math.min(1, 640 / img.width);
                let canvas = document.createElement('canvas');
                canvas.width = Math.round(img.width * scale);
                canvas.height = Math.round(img.height * scale);
                canvas.getContext('2d').drawImage(img, 0, 0, canvas.width, canvas.height);
                this.board.reference = canvas.toDataURL('image/jpeg', 0.92);
                this.renderKeyframes();
            };
            img.src = reader.result;
        };
        reader.readAsDataURL(file);
    }

    /** indices: keyframes to draw (null = the missing ones); makeReference: draw a reference image from the character text first. */
    startKeyframes(indices, makeReference) {
        let board = this.readMeta();
        if (board.shots.length == 0) {
            this.setStatus('h3sb_kf_status', '分鏡表是空的。');
            return;
        }
        if (!board.character.trim()) {
            this.setStatus('h3sb_kf_status', '請先填「角色」描述。');
            return;
        }
        let [width, height] = this.el('h3sb_kf_size').value.split('x').map(v => parseInt(v));
        let body = { storyboard: board, make_reference: makeReference, params: { width: width, height: height } };
        if (indices) {
            body.indices = indices;
        }
        if (board.reference) {
            body.reference = board.reference;
        }
        genericRequest('H3StudioKeyframesStart', body, data => {
            if (data.error) {
                this.setStatus('h3sb_kf_status', data.error);
                return;
            }
            this.kfJob = data.job_id;
            this.kfBusy = data.todo || [];
            this.el('h3sb_kf_cancel').style.display = '';
            this.setStatus('h3sb_kf_status', makeReference ? '生成參考圖中…' : `開始繪製 ${this.kfBusy.length} 張影格（每張約 40 秒）…`);
            this.renderKeyframes();
            this.pollKeyframes();
        }, 0, e => this.setStatus('h3sb_kf_status', `${e}`));
    }

    pollKeyframes() {
        genericRequest('H3StudioKeyframesStatus', { job_id: this.kfJob }, data => {
            let job = data.job;
            if (!job) {
                this.kfJob = null;
                this.renderKeyframes();
                return;
            }
            for (let i of job.Todo) {
                if (job.Frames[i]) {
                    this.board.keyframes[i] = job.Frames[i];
                }
            }
            if (job.Reference && job.Reference.startsWith('View/')) {
                this.board.reference = job.Reference;
            }
            this.kfBusy = job.Todo.filter(i => !job.Frames[i] || i == job.Current);
            let last = job.Log.length ? job.Log[job.Log.length - 1] : '';
            if (job.State == 'running' || job.State == 'queued') {
                this.renderKeyframes();
                this.setStatus('h3sb_kf_status', job.State == 'queued' ? '排隊中（GPU 正在跑其他工作）…' : `繪製中 ${job.Todo.filter(i => job.Frames[i]).length}/${job.Todo.length}｜${last}`);
                setTimeout(() => this.pollKeyframes(), 3000);
                return;
            }
            this.kfJob = null;
            this.kfBusy = [];
            this.el('h3sb_kf_cancel').style.display = 'none';
            this.renderKeyframes();
            this.setStatus('h3sb_kf_status', job.State == 'done' ? `完成。${last}（記得按「存檔」保存影格）` : `${{ failed: '失敗', cancelled: '已取消' }[job.State] || job.State}：${job.Error || last}`);
        }, 0, () => setTimeout(() => this.pollKeyframes(), 5000));
    }

    // ---------- ③ jobs ----------

    startJob() {
        let board = this.readMeta();
        if (board.shots.length == 0) {
            this.setStatus('h3sb_status', '分鏡表是空的：先寫分鏡或匯入。');
            return;
        }
        let params = getGenInput();
        let initImage = typeof params.initimage == 'string' && params.initimage.startsWith('data:image/') ? params.initimage : null;
        for (let key of ['prompt', 'images', 'initimage', 'videoendimage', 'session_id']) {
            delete params[key];
        }
        // Presets selected on the Generate page are applied by the server after (and over) every other value, so a
        // preset like "image to video, 832x480" silently replaced the storyboard's model, resolution and stages. Ignore them.
        let ignoredPresets = Array.isArray(params.presets) ? params.presets : [];
        delete params.presets;
        // The ③ resolution picker wins over the Generate page: there "16:9 + side length 640" means about 640x640 pixels (832x480), not 640 wide.
        let res = this.el('h3sb_res').value;
        if (res) {
            let [w, h] = res.split('x').map(v => parseInt(v));
            params.aspectratio = 'Custom';
            params.width = w;
            params.height = h;
            delete params.sidelength;
            delete params.rawresolution;
        }
        let resText = `${params.width}×${params.height}`;
        let body = { storyboard: board, params: params, chain: this.el('h3sb_chain').checked, title: `${board.title || ''}［${resText}］` };
        if (this.keyframeMode()) {
            let missing = board.keyframes.map((k, i) => k ? -1 : i).filter(i => i >= 0);
            if (missing.length > 0) {
                this.setStatus('h3sb_status', `關鍵影格模式還缺影格 #${missing.join(', #')}：先在 ② 畫好，或關掉關鍵影格模式。`);
                return;
            }
            body.keyframes = board.keyframes;
            body.title = `${board.title || ''}（關鍵影格）［${resText}］`;
        }
        else if (initImage) {
            body.init_image = initImage;
        }
        this.el('h3sb_run').disabled = true;
        genericRequest('H3StudioStoryboardStart', body, data => {
            this.el('h3sb_run').disabled = false;
            if (data.error) {
                this.setStatus('h3sb_status', `無法開始：${data.error}`);
                return;
            }
            this.setStatus('h3sb_status', `已開始工作 ${data.job_id}（${data.shots} 鏡，${resText}）。${ignoredPresets.length ? `已忽略 Generate 頁選取的預設：${ignoredPresets.join('、')}。` : ''}`);
            this.selectedJob = data.job_id;
            this.openPopup();
            this.selectedJob = data.job_id;
            this.refresh();
        }, 0, e => {
            this.el('h3sb_run').disabled = false;
            this.setStatus('h3sb_status', `無法開始：${e}`);
        });
    }

    refresh() {
        genericRequest('H3StudioStoryboardStatus', {}, data => {
            let jobsDiv = this.el('h3sb_jobs');
            jobsDiv.innerHTML = '';
            for (let job of data.jobs || []) {
                let label = { queued: '排隊中', running: '執行中', done: '完成', failed: '失敗', cancelled: '已取消', interrupted: '中斷（SwarmUI 重啟）' }[job.state] || job.state;
                let row = createDiv(null, `h3sb-job h3sb-state-${job.state}`);
                row.innerText = `${job.id}${job.title ? ' ' + job.title : ''}｜${label}｜${job.done}/${job.total} 鏡${job.error ? '｜' + job.error : ''}`;
                if (job.id == this.selectedJob) {
                    row.style.outline = '2px solid #4a9';
                }
                row.addEventListener('click', () => { this.selectedJob = job.id; this.refresh(); this.openPopup(); });
                if (job.state == 'running' || job.state == 'queued') {
                    let cancel = document.createElement('button');
                    cancel.className = 'basic-button h3sb-cancel';
                    cancel.innerText = '取消';
                    cancel.addEventListener('click', ev => {
                        ev.stopPropagation();
                        genericRequest('H3StudioStoryboardCancel', { job_id: job.id }, () => this.refresh());
                    });
                    row.appendChild(cancel);
                }
                jobsDiv.appendChild(row);
            }
            if (this.selectedJob && this.popupOpen()) {
                this.showDetail();
            }
        }, 0, () => {});
    }

    /** The job progress popup: an overlay built once, refreshed every 3 s while open. */
    popup() {
        let overlay = document.getElementById('h3sb_popup');
        if (overlay) {
            return overlay;
        }
        overlay = createDiv('h3sb_popup', 'h3sb-popup-overlay');
        overlay.style.display = 'none';
        let box = createDiv(null, 'h3sb-popup');
        let close = document.createElement('button');
        close.className = 'basic-button h3sb-popup-close';
        close.innerText = '關閉';
        close.addEventListener('click', () => this.closePopup());
        box.appendChild(close);
        box.appendChild(createDiv('h3sb_popup_body', null));
        overlay.appendChild(box);
        overlay.addEventListener('click', ev => {
            if (ev.target == overlay) {
                this.closePopup();
            }
        });
        document.addEventListener('keydown', ev => {
            if (ev.key == 'Escape' && this.popupOpen()) {
                this.closePopup();
            }
        });
        document.body.appendChild(overlay);
        return overlay;
    }

    popupOpen() {
        let overlay = document.getElementById('h3sb_popup');
        return overlay && overlay.style.display != 'none';
    }

    openPopup() {
        let overlay = this.popup();
        if (overlay.style.display == 'none') {
            document.getElementById('h3sb_popup_body').innerHTML = '讀取中…';
        }
        overlay.style.display = 'flex';
        this.showDetail();
        clearInterval(this.popupTimer);
        this.popupTimer = setInterval(() => this.showDetail(), 3000);
    }

    closePopup() {
        clearInterval(this.popupTimer);
        this.popupTimer = null;
        let overlay = document.getElementById('h3sb_popup');
        if (overlay) {
            overlay.style.display = 'none';
            let video = overlay.querySelector('video');
            if (video) {
                video.pause();
            }
        }
    }

    /** Progress lines for one job: state, current shot, time spent on it, average shot time and a rough time left (all from the job log). */
    progressInfo(job) {
        let toSec = t => { let [h, m, s] = t.split(':').map(Number); return h * 3600 + m * 60 + s; };
        let entries = job.Log.map(l => ({ t: toSec(l.slice(0, 8)), msg: l.slice(9) })).filter(e => !isNaN(e.t));
        let now = new Date();
        let nowSec = now.getHours() * 3600 + now.getMinutes() * 60 + now.getSeconds();
        let since = t => (nowSec - t + 86400) % 86400;
        let fmt = s => s >= 60 ? `${Math.floor(s / 60)} 分 ${Math.round(s % 60)} 秒` : `${Math.round(s)} 秒`;
        let doneTimes = entries.map(e => /^Shot \d+\/\d+ done in (\d+)s/.exec(e.msg)).filter(m => m).map(m => parseInt(m[1]));
        let state = { queued: '排隊中', running: '執行中', done: '完成', failed: '失敗', cancelled: '已取消', interrupted: '中斷（SwarmUI 重啟）' }[job.State] || job.State;
        let lines = [`狀態：${state}`];
        if (job.Title) {
            lines.push(`標題：${job.Title}`);
        }
        let total = job.Shots.length;
        if (job.State == 'running') {
            let i = job.Current;
            let frames = job.Frames[i] || 0;
            let last = entries[entries.length - 1];
            let attempts = entries.filter(e => new RegExp(`^Shot ${i + 1} attempt \\d+ failed`).test(e.msg)).length;
            lines.push(`目前：第 ${i + 1}/${total} 鏡${frames ? `（${frames} 影格，約 ${(frames / 24).toFixed(1)} 秒）` : ''}${attempts ? `，第 ${attempts + 1} 次嘗試` : ''}`);
            if (last) {
                lines.push(`這一鏡已跑：${fmt(since(last.t))}`);
            }
            if (doneTimes.length) {
                let avg = doneTimes.reduce((a, b) => a + b, 0) / doneTimes.length;
                lines.push(`平均每鏡：${fmt(avg)}；預估剩餘約 ${fmt(Math.max(0, avg * (total - job.Clips.length) - (last ? since(last.t) : 0)))}`);
            }
            else {
                lines.push('第 1 鏡包含載入模型，通常比後面的鏡頭久；完成一鏡後會顯示預估剩餘時間。');
            }
        }
        else if (doneTimes.length) {
            lines.push(`已完成 ${doneTimes.length} 鏡，平均每鏡 ${fmt(doneTimes.reduce((a, b) => a + b, 0) / doneTimes.length)}`);
        }
        if (job.Error) {
            lines.push(`錯誤：${job.Error}`);
        }
        let info = createDiv(null, 'h3sb-status');
        info.style.whiteSpace = 'pre-line';
        info.innerText = lines.join('\n');
        return info;
    }

    showDetail() {
        genericRequest('H3StudioStoryboardStatus', { job_id: this.selectedJob }, data => {
            let job = data.job;
            if (!job) {
                return;
            }
            if (!this.popupOpen()) {
                return;
            }
            let detail = document.getElementById('h3sb_popup_body');
            let playing = detail.querySelector('video');
            if (playing && job.Final && playing.getAttribute('src') == job.Final) {
                return; // don't restart a video the user is watching
            }
            detail.innerHTML = '';
            let head = document.createElement('h5');
            head.innerText = `工作 ${job.ID}：${job.Clips.length}/${job.Shots.length} 鏡`;
            detail.appendChild(head);
            let bar = document.createElement('progress');
            bar.className = 'h3sb-popup-bar';
            bar.max = Math.max(1, job.Shots.length);
            bar.value = job.Clips.length;
            detail.appendChild(bar);
            detail.appendChild(this.progressInfo(job));
            if (job.State == 'running' || job.State == 'queued') {
                let cancel = document.createElement('button');
                cancel.className = 'basic-button';
                cancel.innerText = '取消這個工作（目前這一鏡跑完後停止）';
                cancel.addEventListener('click', () => genericRequest('H3StudioStoryboardCancel', { job_id: job.ID }, () => this.refresh()));
                detail.appendChild(cancel);
            }
            if (job.Final) {
                let video = document.createElement('video');
                video.src = job.Final;
                video.controls = true;
                video.className = 'h3sb-final';
                detail.appendChild(video);
                let link = document.createElement('a');
                link.href = job.Final;
                link.download = '';
                link.innerText = '下載完整影片';
                detail.appendChild(link);
            }
            let log = document.createElement('pre');
            log.className = 'h3sb-log';
            log.innerText = job.Log.slice(-15).join('\n');
            detail.appendChild(log);
        }, 0, () => {});
    }
}

/** The single storyboard tab instance. */
let h3StoryboardTab = new H3StoryboardTab();
