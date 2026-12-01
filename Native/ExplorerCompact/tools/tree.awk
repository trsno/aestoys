# Builds an indented tree from a tap dump log. Usage: awk -v root=H -v maxd=D -f tools-tree.awk log
/ ADD h=/ { for(i=1;i<=NF;i++){ split($i,kv,"="); if(kv[1]=="h")h=kv[2]; if(kv[1]=="p")p=kv[2]; if(kv[1]=="i")ix=kv[2]; }
  t=$0; sub(/.*type=/,"",t); nm=t; sub(/ name=.*/,"",t); sub(/.*name=/,"",nm);
  if(!(h in seen)){ seen[h]=1; lab[h]=t (nm!=""?" #"nm:""); kids[p]=kids[p] " " ix ":" h } }
function walk(h,d,  arr,n,i,s,c){ if(d>maxd)return; printf "%*s%s [%s]\n", d*2, "", lab[h], h;
  n=split(kids[h],arr," "); for(i=1;i<=n;i++){ split(arr[i],c,":"); walk(c[2],d+1) } }
END { walk(root,0) }
